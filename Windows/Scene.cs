using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Xml;
using System.Xml.Serialization;

namespace Luminous
{
    public sealed class Scene
    {
        public string Name;
        public string FileName;
        public int Effect;
        public int Speed = 100;
        public int Strength = 85;
        public int Light = 100;
        public int Trail, Depth, Lamp;
        public int TrailSize = 50, Length = 50, Glow = 60, Radius = 55;
        public List<SceneProp> Props = new List<SceneProp>();
        public bool Vivify;
        public bool Pinned;
        public string Id;
        public bool Video
        {
            get
            {
                if (FileName == null) return false;
                string ext = Path.GetExtension(FileName).ToLowerInvariant();
                return ext == ".mp4" || ext == ".mov" || ext == ".webm";
            }
        }
        public bool Package { get { return FileName != null && FileName.EndsWith("/index.html", StringComparison.OrdinalIgnoreCase); } }
        public bool Web { get { return FileName != null && FileName.EndsWith(".html", StringComparison.OrdinalIgnoreCase); } }
        public bool StaticPhoto { get { return !Video && !Web; } }
        public bool VivifiedPhoto { get { return StaticPhoto && Vivify; } }
        public bool Dynamic { get { return Web || Video || VivifiedPhoto; } }

        public List<PointLight> Points = new List<PointLight>();

        public Scene Copy()
        {
            var copy = (Scene)MemberwiseClone();
            copy.Points = Points == null ? new List<PointLight>() : Points.ConvertAll(p => p.Copy());
            copy.Props = Props == null ? new List<SceneProp>() : Props.ConvertAll(p => p.Copy());
            return copy;
        }

        public string GetProp(string key, string fallback)
        {
            if (Props != null)
            {
                for (int i = 0; i < Props.Count; i++)
                    if (Props[i] != null && Props[i].Key == key) return Props[i].Value ?? fallback;
            }
            return fallback;
        }

        public void SetProp(string key, string value)
        {
            if (Props == null) Props = new List<SceneProp>();
            for (int i = 0; i < Props.Count; i++)
            {
                if (Props[i] != null && Props[i].Key == key)
                {
                    Props[i].Value = value;
                    return;
                }
            }
            Props.Add(new SceneProp { Key = key, Value = value });
        }

        public bool PropsEqual(Scene other)
        {
            if (other == null) return false;
            var a = Props ?? new List<SceneProp>();
            var b = other.Props ?? new List<SceneProp>();
            var mapA = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int i = 0; i < a.Count; i++)
                if (a[i] != null && !string.IsNullOrEmpty(a[i].Key)) mapA[a[i].Key] = a[i].Value ?? "";
            var mapB = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int i = 0; i < b.Count; i++)
                if (b[i] != null && !string.IsNullOrEmpty(b[i].Key)) mapB[b[i].Key] = b[i].Value ?? "";
            if (mapA.Count != mapB.Count) return false;
            foreach (var kv in mapA)
            {
                string otherVal;
                if (!mapB.TryGetValue(kv.Key, out otherVal) || !string.Equals(kv.Value, otherVal, StringComparison.Ordinal))
                    return false;
            }
            return true;
        }

        public void RestoreLight()
        {
            if (Lamp > 0 && Points.Count == 0)
                Points.Add(new PointLight { Tone = Lamp, Power = Glow, Reach = Radius });
            Lamp = 0;
        }

        public bool IsValid()
        {
            return Points != null && Points.Count <= 4 && Points.TrueForAll(p => p != null && p.Valid())
                && Name != null && FileName != null && Store.IsSafeLocalPath(FileName) && Effect >= 0 && Effect < 12
                && Trail >= 0 && Trail <= 4 && Lamp >= 0 && Lamp <= 4
                && TrailSize >= 0 && TrailSize <= 100 && Length >= 0 && Length <= 100
                && Depth >= 0 && Depth <= 100 && Glow >= 0 && Glow <= 100 && Radius >= 0 && Radius <= 100
                && Speed >= 25 && Speed <= 200 && Light >= 0 && Light <= 100
                && Strength >= 0 && Strength <= 100;
        }

        public BitmapSource Picture(int size)
        {
            if (Images.Builtins.Exists(item => item.FileName == FileName))
                return Images.Resource(Web ? "t" + Path.GetFileNameWithoutExtension(FileName) + ".jpg" : (size <= 640 ? "t" : "") + FileName, size);
            if (!Store.IsLocal(FileName)) throw new InvalidDataException("文件路径无效");
            if (Video)
            {
                string full = Path.Combine(Store.Folder, FileName);
                if (!File.Exists(full)) throw new FileNotFoundException("找不到视频文件。", full);
                string stem = Path.GetFileNameWithoutExtension(FileName);
                string thumb = Path.Combine(Store.Folder, stem + ".thumb.jpg");
                if (File.Exists(thumb))
                {
                    try
                    {
                        using (var input = File.OpenRead(thumb)) return Images.Decode(input, size);
                    }
                    catch (Exception) { }
                }
                return Images.Resource("icon.png", 420);
            }
            if (Package)
            {
                string id = FileName.Substring(0, FileName.IndexOf('/'));
                string dir = Path.Combine(Store.Folder, id);
                if (!File.Exists(Path.Combine(dir, "index.html"))) throw new FileNotFoundException("找不到场景包入口。");
                foreach (string name in new[] { "preview.jpg", "preview.png", "thumb.jpg", "cover.jpg", "preview.webp" })
                {
                    string p = Path.Combine(dir, name);
                    if (File.Exists(p))
                    {
                        try
                        {
                            using (var f = File.OpenRead(p)) return Images.Decode(f, size);
                        }
                        catch (Exception) { }
                    }
                }
                return Images.Resource("icon.png", 420);
            }
            if (Dynamic && !StaticPhoto && File.Exists(Path.Combine(Store.Folder, FileName))) return Images.Resource("icon.png", 420);
            using (var file = File.OpenRead(Path.Combine(Store.Folder, FileName)))
                return Images.Decode(file, size);
        }
    }

    public sealed class Store
    {
        public static readonly string Folder = LibraryFolder();

        static string LibraryFolder()
        {
            var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var current = Path.Combine(root, "LuminousWallpaper");
            var legacy = Path.Combine(root, "LumaWallpaper");
            if (!File.Exists(Path.Combine(current, "library.xml")) && File.Exists(Path.Combine(legacy, "library.xml")))
                return legacy;
            return current;
        }
        static readonly string Database = Path.Combine(Folder, "library.xml");
        static readonly XmlSerializer Serializer = new XmlSerializer(typeof(Store));
        public List<Scene> Saved = new List<Scene>();
        public List<string> PinnedBuiltins = new List<string>();
        public List<string> Order = new List<string>();
        public List<string> PinnedOrder;
        public Scene Active;
        public bool Paused;
        public Preferences Settings = new Preferences();

        static void MigrateLegacyBuiltin(Scene s)
        {
            if (s == null || s.FileName == null) return;
            if (Images.Builtins.Exists(b => b.FileName == s.FileName)) return;
            if (Store.IsLocal(s.FileName)) return;
            int idx;
            if (int.TryParse(Path.GetFileNameWithoutExtension(s.FileName), out idx) && Images.Builtins.Count > 0)
                s.FileName = Images.Builtins[Math.Abs(idx) % Images.Builtins.Count].FileName;
        }

        public static Store Read()
        {
            if (!File.Exists(Database)) return new Store();
            using (var reader = XmlReader.Create(Database, new XmlReaderSettings { XmlResolver = null }))
            {
                var store = (Store)Serializer.Deserialize(reader);
                store.Saved.RemoveAll(s => s == null || !s.IsValid());
                if (store.Active != null && !store.Active.IsValid()) store.Active = null;
                foreach (var item in store.Saved)
                {
                    MigrateLegacyBuiltin(item);
                    item.RestoreLight();
                    if (item.Props == null) item.Props = new List<SceneProp>();
                    if (string.IsNullOrEmpty(item.Id)) item.Id = Guid.NewGuid().ToString("N");
                }
                if (store.Active != null) { MigrateLegacyBuiltin(store.Active); store.Active.RestoreLight(); if (store.Active.Props == null) store.Active.Props = new List<SceneProp>(); }
                if (store.Settings == null) store.Settings = new Preferences();
                if (store.PinnedBuiltins == null) store.PinnedBuiltins = new List<string>();
                if (store.Order == null) store.Order = new List<string>();
                return store;
            }
        }

        public void Write()
        {
            Directory.CreateDirectory(Folder);
            string temp = Database + ".tmp";
            using (var file = File.Create(temp)) Serializer.Serialize(file, this);
            if (File.Exists(Database)) File.Replace(temp, Database, null);
            else File.Move(temp, Database);
        }

        public static bool IsLocal(string file)
        {
            if (!IsSafeLocalPath(file)) return false;
            Guid id;
            if (file.EndsWith("/index.html", StringComparison.OrdinalIgnoreCase))
            {
                string folder = file.Substring(0, file.Length - "/index.html".Length);
                return Guid.TryParseExact(folder, "N", out id);
            }
            string ext = Path.GetExtension(file).ToLowerInvariant();
            return (ext == ".jpg" || ext == ".html" || ext == ".mp4" || ext == ".mov" || ext == ".webm")
                && Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out id);
        }

        // Mirrors the macOS Scene.isSafeLocalPath trust boundary: only a bare
        // file name inside the library or "<GUID>/index.html" is representable.
        public static bool IsSafeLocalPath(string file)
        {
            if (string.IsNullOrEmpty(file)) return false;
            if (file.EndsWith("/index.html", StringComparison.OrdinalIgnoreCase))
            {
                string folder = file.Substring(0, file.Length - "/index.html".Length);
                Guid id;
                return folder.IndexOf('/') < 0 && folder.IndexOf('\\') < 0
                    && Guid.TryParseExact(folder, "N", out id);
            }
            if (file.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
            return string.Equals(file, Path.GetFileName(file), StringComparison.Ordinal)
                && file != "." && file != "..";
        }

        public void DiscardUnused(string file)
        {
            if (!IsLocal(file) || (Active != null && Active.FileName == file)
                || Saved.Exists(s => s.FileName == file)) return;
            try
            {
                string root = Path.GetFullPath(Folder);
                if (!root.EndsWith("\\", StringComparison.Ordinal)) root += "\\";
                if (file.EndsWith("/index.html", StringComparison.OrdinalIgnoreCase))
                {
                    string folder = Path.GetFullPath(Path.Combine(Folder, file.Substring(0, file.IndexOf('/'))));
                    if (!folder.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return;
                    if (Directory.Exists(folder))
                    {
                        var info = new DirectoryInfo(folder);
                        bool link = (info.Attributes & FileAttributes.ReparsePoint) != 0;
                        Directory.Delete(folder, !link);
                    }
                    return;
                }
                string full = Path.GetFullPath(Path.Combine(Folder, file));
                if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return;
                if (File.Exists(full)) File.Delete(full);
                string ext = Path.GetExtension(file).ToLowerInvariant();
                if (ext == ".mp4" || ext == ".mov" || ext == ".webm")
                {
                    string thumb = Path.Combine(Folder, Path.GetFileNameWithoutExtension(file) + ".thumb.jpg");
                    if (File.Exists(thumb)) File.Delete(thumb);
                }
            }
            catch (Exception) { }
        }

        static byte[] DecodeHtmlToUtf8(byte[] raw)
        {
            if (raw.Length >= 2 && raw[0] == 0xFF && raw[1] == 0xFE)
                return System.Text.Encoding.UTF8.GetBytes(System.Text.Encoding.Unicode.GetString(raw, 2, raw.Length - 2));
            if (raw.Length >= 2 && raw[0] == 0xFE && raw[1] == 0xFF)
                return System.Text.Encoding.UTF8.GetBytes(System.Text.Encoding.BigEndianUnicode.GetString(raw, 2, raw.Length - 2));
            // Some Windows tools save UTF-16LE without a BOM. A short NUL-byte
            // pattern check avoids mis-decoding it as GBK/UTF-8 mojibake.
            if (raw.Length >= 4 && (raw.Length % 2) == 0)
            {
                int zeroEven = 0, zeroOdd = 0, pairs = Math.Min(raw.Length / 2, 512);
                for (int i = 0; i < pairs; i++)
                {
                    if (raw[i * 2] == 0) zeroEven++;
                    if (raw[i * 2 + 1] == 0) zeroOdd++;
                }
                if (zeroOdd > pairs * 3 / 10 && zeroEven < pairs / 20)
                    return System.Text.Encoding.UTF8.GetBytes(System.Text.Encoding.Unicode.GetString(raw));
                if (zeroEven > pairs * 3 / 10 && zeroOdd < pairs / 20)
                    return System.Text.Encoding.UTF8.GetBytes(System.Text.Encoding.BigEndianUnicode.GetString(raw));
            }
            try
            {
                new System.Text.UTF8Encoding(false, true).GetCharCount(raw);
                return raw;
            }
            catch (System.Text.DecoderFallbackException)
            {
                System.Text.Encoding fallback;
                try { fallback = System.Text.Encoding.GetEncoding(54936); }
                catch (Exception) { throw new InvalidDataException("无法读取该 HTML 文件（支持 UTF-8 / UTF-16 / GBK）。"); }
                try { return System.Text.Encoding.UTF8.GetBytes(fallback.GetString(raw)); }
                catch (Exception) { throw new InvalidDataException("无法读取该 HTML 文件（支持 UTF-8 / UTF-16 / GBK）。"); }
            }
        }

        Scene ImportPage(string source)
        {
            long limit = 64L * 1024 * 1024;
            long size = new FileInfo(source).Length;
            if (size == 0 || size > limit) throw new InvalidDataException("请选择 64 MB 以内的单文件 HTML。");
            var bytes = DecodeHtmlToUtf8(File.ReadAllBytes(source));
            if (bytes.Length == 0 || bytes.Length > limit) throw new InvalidDataException("转换后的 HTML 超过 64 MB 限制。");
            var item = new Scene { Name = Path.GetFileNameWithoutExtension(source),
                FileName = Guid.NewGuid().ToString("N") + ".html", Strength = 0 };
            Directory.CreateDirectory(Folder);
            try
            {
                File.WriteAllBytes(Path.Combine(Folder, item.FileName), bytes);
                item.Id = Guid.NewGuid().ToString("N");
                Saved.Add(item);
                Write();
                return item;
            }
            catch
            {
                Saved.Remove(item);
                DiscardUnused(item.FileName);
                throw;
            }
        }

        Scene ImportVideo(string source, string ext)
        {
            long limit = 512L * 1024 * 1024;
            long size = new FileInfo(source).Length;
            if (size <= 0 || size > limit) throw new InvalidDataException("请选择 512 MB 以内的视频文件（MP4 / MOV / WebM）。");
            string id = Guid.NewGuid().ToString("N");
            var item = new Scene { Name = Path.GetFileNameWithoutExtension(source),
                FileName = id + ext, Strength = 0 };
            Directory.CreateDirectory(Folder);
            string thumbPath = Path.Combine(Folder, id + ".thumb.jpg");
            try
            {
                File.Copy(source, Path.Combine(Folder, item.FileName), true);
                if (ext == ".mp4" || ext == ".mov")
                {
                    try { VideoThumbnails.Create(Path.Combine(Folder, item.FileName), thumbPath); }
                    catch (Exception) { }
                }
                item.Id = Guid.NewGuid().ToString("N");
                Saved.Add(item);
                Write();
                return item;
            }
            catch
            {
                Saved.Remove(item);
                DiscardUnused(item.FileName);
                try { if (File.Exists(thumbPath)) File.Delete(thumbPath); } catch (Exception) { }
                throw;
            }
        }

        static readonly long MaxPackageBytes = 256L * 1024 * 1024;

        static void CopyBounded(Stream input, Stream output, ref long total, long limit, string message)
        {
            byte[] buffer = new byte[81920];
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                total += read;
                if (total > limit) throw new InvalidDataException(message);
                output.Write(buffer, 0, read);
            }
        }

        static long ActualDirectoryBytes(string dir)
        {
            long total = 0;
            foreach (string file in Directory.GetFiles(dir)) total += new FileInfo(file).Length;
            foreach (string child in Directory.GetDirectories(dir)) total += ActualDirectoryBytes(child);
            return total;
        }

        static void CopyDirectoryChecked(string sourceDir, string destDir, ref long total, long limit)
        {
            string message = "Web 场景包解压后不能超过 256 MB。";
            var sourceInfo = new DirectoryInfo(sourceDir);
            if ((sourceInfo.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Web 场景包不能包含符号链接或目录联接。");
            Directory.CreateDirectory(destDir);
            foreach (string file in Directory.GetFiles(sourceDir))
            {
                var info = new FileInfo(file);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Web 场景包不能包含符号链接或目录联接。");
                using (var input = info.OpenRead())
                using (var output = File.Create(Path.Combine(destDir, info.Name)))
                    CopyBounded(input, output, ref total, limit, message);
            }
            foreach (string dir in Directory.GetDirectories(sourceDir))
                CopyDirectoryChecked(dir, Path.Combine(destDir, Path.GetFileName(dir)), ref total, limit);
        }

        static string LocatePackageRoot(string stage)
        {
            if (File.Exists(Path.Combine(stage, "index.html"))) return stage;
            var subdirs = new List<string>();
            foreach (var d in Directory.GetDirectories(stage))
                if (!Path.GetFileName(d).Equals("__MACOSX", StringComparison.OrdinalIgnoreCase)) subdirs.Add(d);
            if (subdirs.Count == 1 && File.Exists(Path.Combine(subdirs[0], "index.html")))
                return subdirs[0];
            return null;
        }

        Scene ImportZipPackage(string source)
        {
            long maxTotal = MaxPackageBytes;
            string id = Guid.NewGuid().ToString("N");
            string stage = Path.Combine(Path.GetTempPath(), "LuminousPkg_" + id);
            string dest = Path.Combine(Folder, id);
            Directory.CreateDirectory(stage);
            try
            {
                long total = 0;
                using (var archive = ZipFile.OpenRead(source))
                {
                    string stageFull = Path.GetFullPath(stage);
                    if (!stageFull.EndsWith("\\", StringComparison.Ordinal)) stageFull += "\\";
                    foreach (var entry in archive.Entries)
                    {
                        if (string.IsNullOrEmpty(entry.Name)) continue;
                        string outPath = Path.GetFullPath(Path.Combine(stage, entry.FullName));
                        if (!outPath.StartsWith(stageFull, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("ZIP 场景包包含不安全的路径。");
                        Directory.CreateDirectory(Path.GetDirectoryName(outPath));
                        // Count bytes that are actually written instead of trusting
                        // the uncompressed size declared in the ZIP directory.
                        using (var input = entry.Open())
                        using (var output = File.Create(outPath))
                            CopyBounded(input, output, ref total, maxTotal, "Web 场景包解压后不能超过 256 MB。");
                    }
                }
                if (ActualDirectoryBytes(stage) > maxTotal)
                    throw new InvalidDataException("Web 场景包解压后不能超过 256 MB。");
                string contentRoot = LocatePackageRoot(stage);
                if (contentRoot == null || !File.Exists(Path.Combine(contentRoot, "index.html")))
                    throw new InvalidDataException("ZIP 场景包根目录必须包含 index.html。");

                Directory.CreateDirectory(Folder);
                long copied = 0;
                try { CopyDirectoryChecked(contentRoot, dest, ref copied, maxTotal); }
                catch { try { if (Directory.Exists(dest)) Directory.Delete(dest, true); } catch (Exception) { } throw; }
                var item = new Scene { Name = Path.GetFileNameWithoutExtension(source),
                    FileName = id + "/index.html", Strength = 0 };
                item.Id = Guid.NewGuid().ToString("N");
                Saved.Add(item);
                try { Write(); return item; }
                catch
                {
                    Saved.Remove(item);
                    DiscardUnused(item.FileName);
                    throw;
                }
            }
            finally
            {
                try { if (Directory.Exists(stage)) Directory.Delete(stage, true); } catch (Exception) { }
            }
        }

        Scene ImportDirectoryPackage(string source)
        {
            string root = Path.GetFullPath(source);
            if (!File.Exists(Path.Combine(root, "index.html")))
                throw new InvalidDataException("所选文件夹根目录必须包含 index.html。");
            long maxTotal = MaxPackageBytes;
            string id = Guid.NewGuid().ToString("N");
            string dest = Path.Combine(Folder, id);
            Directory.CreateDirectory(Folder);
            try
            {
                long copied = 0;
                CopyDirectoryChecked(root, dest, ref copied, maxTotal);
                var item = new Scene { Name = new DirectoryInfo(root.TrimEnd('\\', '/')).Name,
                    FileName = id + "/index.html", Strength = 0 };
                item.Id = Guid.NewGuid().ToString("N");
                Saved.Add(item);
                try { Write(); return item; }
                catch
                {
                    Saved.Remove(item);
                    DiscardUnused(item.FileName);
                    throw;
                }
            }
            catch
            {
                if (Directory.Exists(dest))
                {
                    try { Directory.Delete(dest, true); } catch (Exception) { }
                }
                throw;
            }
        }

        public Scene Import(string source)
        {
            if (Directory.Exists(source)) return ImportDirectoryPackage(source);
            string ext = Path.GetExtension(source).ToLowerInvariant();
            if (ext == ".zip") return ImportZipPackage(source);
            if (ext == ".mp4" || ext == ".mov" || ext == ".webm") return ImportVideo(source, ext);
            if (ext == ".htm" || ext == ".html") return ImportPage(source);
            int orientation;
            using (var stream = File.OpenRead(source)) orientation = Images.ReadOrientation(stream);
            BitmapSource image;
            using (var stream = File.OpenRead(source)) image = Images.Decode(stream, 3840);
            image = Images.Rotate(image, orientation);
            var item = new Scene { Name = Path.GetFileNameWithoutExtension(source),
                FileName = Guid.NewGuid().ToString("N") + ".jpg" };
            Directory.CreateDirectory(Folder);
            var encoder = new JpegBitmapEncoder { QualityLevel = 94 };
            encoder.Frames.Add(BitmapFrame.Create(image));
            try
            {
                using (var output = File.Create(Path.Combine(Folder, item.FileName))) encoder.Save(output);
                item.Id = Guid.NewGuid().ToString("N");
                Saved.Add(item);
                Write();
                return item;
            }
            catch
            {
                Saved.Remove(item);
                DiscardUnused(item.FileName);
                throw;
            }
        }
    }

    static class Images
    {
        public static readonly List<Scene> Builtins = LoadScenes();

        static List<Scene> LoadScenes()
        {
            var items = new List<Scene>();
            foreach (var row in Catalog("scenes.csv"))
            {
                var item = new Scene { FileName = row[0], Name = row[1],
                    Effect = int.Parse(row[2]), Strength = int.Parse(row[3]) };
                if (item.IsValid()) items.Add(item);
            }
            return items;
        }

        public static IEnumerable<string[]> Catalog(string name)
        {
            using (var file = new StreamReader(Open(name)))
            {
                file.ReadLine();
                string line;
                while ((line = file.ReadLine()) != null) yield return line.Split(',');
            }
        }

        public static Stream Open(string name)
        {
            return Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
        }

        public static BitmapSource Resource(string name, int size)
        {
            using (var stream = Open(name)) return Decode(stream, size);
        }

        public static BitmapSource Decode(Stream file, int limit)
        {
            var info = BitmapFrame.Create(file, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            var image = new BitmapImage();
            int width = info.PixelWidth, height = info.PixelHeight;
            image.BeginInit();
            if (Math.Max(width, height) > limit)
            {
                if (width > height) image.DecodePixelWidth = limit;
                else image.DecodePixelHeight = limit;
            }
            file.Position = 0;
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = file;
            image.EndInit();
            image.Freeze();
            return image;
        }

        static int ReadExifOrientation(byte[] data, int tiffStart)
        {
            if (data == null || tiffStart < 0 || tiffStart + 8 > data.Length) return 1;
            bool little;
            if (data[tiffStart] == (byte)'I' && data[tiffStart + 1] == (byte)'I') little = true;
            else if (data[tiffStart] == (byte)'M' && data[tiffStart + 1] == (byte)'M') little = false;
            else return 1;
            Func<int, int> u16 = offset => {
                if (offset < 0 || offset + 2 > data.Length) return 0;
                return little ? data[offset] | (data[offset + 1] << 8) : (data[offset] << 8) | data[offset + 1];
            };
            Func<int, long> u32 = offset => {
                if (offset < 0 || offset + 4 > data.Length) return 0;
                long value = little
                    ? (uint)(data[offset] | (data[offset + 1] << 8) | (data[offset + 2] << 16) | (data[offset + 3] << 24))
                    : (uint)((data[offset] << 24) | (data[offset + 1] << 16) | (data[offset + 2] << 8) | data[offset + 3]);
                return value;
            };
            if (u16(tiffStart + 2) != 42) return 1;
            long firstIfd = tiffStart + u32(tiffStart + 4);
            if (firstIfd < tiffStart || firstIfd + 2 > data.Length) return 1;
            int count = u16((int)firstIfd);
            for (int i = 0; i < count; i++)
            {
                int entry = (int)firstIfd + 2 + i * 12;
                if (entry + 12 > data.Length) break;
                if (u16(entry) != 0x0112) continue;
                if (u16(entry + 2) != 3 || u32(entry + 4) < 1) return 1;
                int value = u16(entry + 8);
                return value >= 1 && value <= 8 ? value : 1;
            }
            return 1;
        }

        // EXIF Orientation (0x0112) lives in the first JPEG APP1 Exif segment.
        // Returns 1 for non-JPEG data, missing metadata or malformed segments.
        public static int ReadOrientation(Stream stream)
        {
            if (stream == null || !stream.CanSeek) return 1;
            try
            {
                long origin = stream.Position;
                if (stream.ReadByte() != 0xFF || stream.ReadByte() != 0xD8) return 1;
                while (true)
                {
                    int lead = stream.ReadByte();
                    if (lead < 0) return 1;
                    if (lead != 0xFF) continue;
                    int marker = stream.ReadByte();
                    while (marker == 0xFF) marker = stream.ReadByte();
                    if (marker < 0 || marker == 0xD9 || marker == 0xDA) return 1;
                    if (marker == 0x01 || (marker >= 0xD0 && marker <= 0xD8)) continue;
                    int hi = stream.ReadByte(), lo = stream.ReadByte();
                    if (hi < 0 || lo < 0) return 1;
                    int length = (hi << 8) | lo;
                    if (length < 2) return 1;
                    int payload = length - 2;
                    if (marker == 0xE1 && payload >= 6)
                    {
                        byte[] data = new byte[payload];
                        int read = 0;
                        while (read < payload)
                        {
                            int got = stream.Read(data, read, payload - read);
                            if (got <= 0) break;
                            read += got;
                        }
                        if (read < 6) return 1;
                        if (data[0] == (byte)'E' && data[1] == (byte)'x' && data[2] == (byte)'i' &&
                            data[3] == (byte)'f' && data[4] == 0 && data[5] == 0)
                            return ReadExifOrientation(data, 6);
                    }
                    else
                    {
                        if (stream.CanSeek) stream.Seek(payload, SeekOrigin.Current);
                        else { for (int i = 0; i < payload; i++) if (stream.ReadByte() < 0) return 1; }
                    }
                }
            }
            catch (Exception) { return 1; }
        }

        // Apply the EXIF orientation so imported photos match macOS ImageIO's
        // kCGImageSourceCreateThumbnailWithTransform behaviour.
        public static int ReadWicOrientation(Stream stream)
        {
            if (stream == null || !stream.CanSeek) return 1;
            try
            {
                stream.Position = 0;
                var frame = BitmapFrame.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                var meta = frame.Metadata as BitmapMetadata;
                if (meta != null)
                {
                    foreach (string query in new[] { "System.Photo.Orientation", "/app1/ifd/{ushort=274}", "/ifd/{ushort=274}" })
                    {
                        try
                        {
                            if (meta.ContainsQuery(query))
                            {
                                object raw = meta.GetQuery(query);
                                if (raw != null)
                                {
                                    int val = Convert.ToInt32(raw);
                                    if (val >= 1 && val <= 8) return val;
                                }
                            }
                        }
                        catch (Exception) { }
                    }
                }
            }
            catch (Exception) { }
            return 1;
        }

        public static BitmapSource Rotate(BitmapSource source, int orientation)
        {
            if (source == null || orientation <= 1 || orientation > 8) return source;
            BitmapSource result = source;
            if (orientation == 2 || orientation == 5 || orientation == 7)
                result = new TransformedBitmap(result, new ScaleTransform(-1, 1));
            double angle = 0;
            if (orientation == 3) angle = 180;
            else if (orientation == 4) result = new TransformedBitmap(result, new ScaleTransform(1, -1));
            else if (orientation == 5 || orientation == 8) angle = -90;
            else if (orientation == 6 || orientation == 7) angle = 90;
            if (angle != 0) result = new TransformedBitmap(result, new RotateTransform(angle));
            if (result.CanFreeze) result.Freeze();
            return result;
        }
    }

    sealed partial class Wallpaper : Grid
    {
        readonly CenterFillImage photo = new CenterFillImage();
        readonly Canvas particles = new Canvas();
        readonly Border shade = new Border { Background = Brushes.Black };
        readonly List<AnimationClock> clocks = new List<AnimationClock>();
        static readonly int[] Dx = { 0, 0, -1, 1, 1, 0, 0, 1, 0, -1, 0, 1 };
        static readonly int[] Dy = { -1, 1, 1, -1, 1, 1, -1, 1, -1, 1, -1, -1 };
        static readonly double[] Seconds = { 14, 8, 3.2, 20, 10, 1.25, 9, 8, 5, 12, 16, 17 };
        int effect = -1;
        int speed = 100;
        bool suspended;
        bool stopped;
        Preferences renderPrefs = new Preferences();

        public Wallpaper()
        {
            ClipToBounds = true;
            Background = Brushes.Black;
            Setup();
            SizeChanged += (o, e) => Rebuild(true);
        }

        public void ApplyPreferences(Preferences prefs)
        {
            if (prefs == null) return;
            bool fpsChanged = renderPrefs.SafeFps() != prefs.SafeFps();
            renderPrefs = prefs.Copy();
            if (page != null) page.SetQuality(renderPrefs.SafeFps(), renderPrefs.QualityScale());
            if (fpsChanged && scene != null && !scene.Dynamic && effect >= 0 && ActualHeight >= 1)
                Rebuild(false);
        }

        public void SetSceneProps(List<SceneProp> props)
        {
            if (page != null) page.SetProps(props);
        }

        public void SendAudio(AudioTelemetry frame)
        {
            if (page != null) page.SendAudio(frame);
        }

        public void SendMedia(MediaTelemetry info)
        {
            lastMedia = info ?? MediaTelemetry.Empty;
            if (page != null) page.SendMedia(lastMedia);
        }

        public void Render(Scene scene, BitmapSource image)
        {
            bool changed = this.scene == null || this.scene.FileName != scene.FileName || this.scene.Vivify != scene.Vivify;
            bool relight = changed || image != null || !SameLights(scene);
            Configure(scene);
            if (image != null) photo.Source = scene.Dynamic ? null : image;
            else if (scene.Dynamic) photo.Source = null;
            shade.Opacity = 1 - scene.Light / 100.0;
            particles.Opacity = scene.Strength / 100.0;
            speed = scene.Speed;
            if (changed || scene.Effect != effect)
            {
                effect = scene.Effect;
                Rebuild(relight);
            }
            else if (relight) Relight(image != null);
            UpdateClocks();
        }

        public void Pause(bool pause)
        {
            suspended = pause;
            UpdateTimer();
            if (page != null) page.Pause(pause);
            UpdateClocks();
        }

        void UpdateClocks()
        {
            bool pause = suspended;
            if (page != null) page.SetSpeed(speed / 100.0);
            foreach (var clock in clocks)
            {
                clock.Controller.SpeedRatio = speed / 100.0;
                if (pause) clock.Controller.Pause();
                else if (stopped) clock.Controller.Resume();
            }
            stopped = pause;
        }

        void Slide(TranslateTransform transform, DependencyProperty axis, double distance, double seconds)
        {
            if (distance == 0) return;
            var animation = new DoubleAnimation(0, distance, TimeSpan.FromSeconds(seconds));
            animation.RepeatBehavior = RepeatBehavior.Forever;
            Timeline.SetDesiredFrameRate(animation, Math.Min(60, renderPrefs.SafeFps()));
            var clock = animation.CreateClock();
            transform.ApplyAnimationClock(axis, clock);
            clocks.Add(clock);
        }

        public void Clear()
        {
            foreach (var clock in clocks) clock.Controller.Remove();
            clocks.Clear();
            particles.Children.Clear();
        }

        bool SameLights(Scene next)
        {
            if (scene.Points.Count != next.Points.Count) return false;
            for (int i = 0; i < scene.Points.Count; i++)
                if (!scene.Points[i].Matches(next.Points[i])) return false;
            return true;
        }

        void Rebuild(bool relight)
        {
            Clear();
            if (effect < 0 || ActualHeight < 1) return;
            if (relight) Relight(true);
            Landscape();
            var image = Images.Resource("fx" + effect + ".png", 768);
            for (int i = 0; i < 2; i++)
            {
                double size = Math.Ceiling(ActualHeight * (i == 0 ? .74 : .51));
                var brush = new ImageBrush(image) {
                    TileMode = TileMode.Tile, ViewportUnits = BrushMappingMode.Absolute,
                    Viewport = new Rect(0, 0, size, size)
                };
                brush.Freeze();
                var shift = new TranslateTransform();
                var plane = new Border { Width = ActualWidth + 2 * size, Height = ActualHeight + 2 * size,
                    Background = brush, RenderTransform = shift, Opacity = i == 0 ? 1 : .56 };
                Canvas.SetTop(plane, -size);
                Canvas.SetLeft(plane, -size);
                particles.Children.Add(plane);
                double duration = Seconds[effect] * (i == 0 ? 1 : 1.35);
                Slide(shift, TranslateTransform.XProperty, size * Dx[effect], duration);
                Slide(shift, TranslateTransform.YProperty, size * Dy[effect], duration);
            }
            UpdateClocks();
        }
    }
}
