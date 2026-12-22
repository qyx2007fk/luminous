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

        public void RestoreLight()
        {
            if (Lamp > 0 && Points.Count == 0)
                Points.Add(new PointLight { Tone = Lamp, Power = Glow, Reach = Radius });
            Lamp = 0;
        }

        public bool IsValid()
        {
            return Points != null && Points.Count <= 4 && Points.TrueForAll(p => p != null && p.Valid())
                && Name != null && FileName != null && Effect >= 0 && Effect < 12
                && Trail >= 0 && Trail <= 4 && Lamp >= 0 && Lamp <= 4
                && TrailSize >= 0 && TrailSize <= 100 && Length >= 0 && Length <= 100
                && Depth >= 0 && Depth <= 100 && Glow >= 0 && Glow <= 100 && Radius >= 0 && Radius <= 100
                && Speed >= 25 && Speed <= 200 && Light >= 15 && Light <= 100
                && Strength >= 0 && Strength <= 100;
        }

        public BitmapSource Picture(int size)
        {
            if (Images.Builtins.Exists(item => item.FileName == FileName))
                return Images.Resource(Web ? "t" + Path.GetFileNameWithoutExtension(FileName) + ".jpg" : (size <= 640 ? "t" : "") + FileName, size);
            if (!Store.IsLocal(FileName)) throw new InvalidDataException("文件路径无效");
            if (Package)
            {
                string id = FileName.Substring(0, FileName.IndexOf('/'));
                string dir = Path.Combine(Store.Folder, id);
                if (!File.Exists(Path.Combine(dir, "index.html"))) throw new FileNotFoundException("找不到场景包入口。");
                foreach (string name in new[] { "preview.jpg", "preview.png", "thumb.jpg", "cover.jpg" })
                {
                    string p = Path.Combine(dir, name);
                    if (File.Exists(p))
                    {
                        using (var f = File.OpenRead(p)) return Images.Decode(f, size);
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
                foreach (var item in store.Saved) { MigrateLegacyBuiltin(item); item.RestoreLight(); if (item.Props == null) item.Props = new List<SceneProp>(); }
                if (store.Active != null) { MigrateLegacyBuiltin(store.Active); store.Active.RestoreLight(); if (store.Active.Props == null) store.Active.Props = new List<SceneProp>(); }
                if (store.Settings == null) store.Settings = new Preferences();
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
            if (string.IsNullOrEmpty(file)) return false;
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

        public void DiscardUnused(string file)
        {
            if (!IsLocal(file) || (Active != null && Active.FileName == file)
                || Saved.Exists(s => s.FileName == file)) return;
            try
            {
                if (file.EndsWith("/index.html", StringComparison.OrdinalIgnoreCase))
                {
                    string folder = Path.Combine(Folder, file.Substring(0, file.IndexOf('/')));
                    if (Directory.Exists(folder)) Directory.Delete(folder, true);
                    return;
                }
                string full = Path.Combine(Folder, file);
                if (File.Exists(full)) File.Delete(full);
            }
            catch (Exception) { }
        }

        static byte[] DecodeHtmlToUtf8(byte[] raw)
        {
            if (raw.Length >= 2 && raw[0] == 0xFF && raw[1] == 0xFE)
                return System.Text.Encoding.UTF8.GetBytes(System.Text.Encoding.Unicode.GetString(raw, 2, raw.Length - 2));
            if (raw.Length >= 2 && raw[0] == 0xFE && raw[1] == 0xFF)
                return System.Text.Encoding.UTF8.GetBytes(System.Text.Encoding.BigEndianUnicode.GetString(raw, 2, raw.Length - 2));
            try
            {
                new System.Text.UTF8Encoding(false, true).GetCharCount(raw);
                return raw;
            }
            catch (System.Text.DecoderFallbackException)
            {
                System.Text.Encoding fallback;
                try { fallback = System.Text.Encoding.GetEncoding(54936); }
                catch (Exception) { fallback = System.Text.Encoding.Default; }
                return System.Text.Encoding.UTF8.GetBytes(fallback.GetString(raw));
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
            var item = new Scene { Name = Path.GetFileNameWithoutExtension(source),
                FileName = Guid.NewGuid().ToString("N") + ext, Strength = 0 };
            Directory.CreateDirectory(Folder);
            try
            {
                File.Copy(source, Path.Combine(Folder, item.FileName), true);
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

        Scene ImportPackage(string source)
        {
            long maxTotal = 256L * 1024 * 1024;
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
                        total += entry.Length;
                        if (total > maxTotal) throw new InvalidDataException("Web 场景包解压后不能超过 256 MB。");
                        string outPath = Path.GetFullPath(Path.Combine(stage, entry.FullName));
                        if (!outPath.StartsWith(stageFull, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("ZIP 场景包包含不安全的路径。");
                        Directory.CreateDirectory(Path.GetDirectoryName(outPath));
                        entry.ExtractToFile(outPath, true);
                    }
                }
                string contentRoot = stage;
                if (!File.Exists(Path.Combine(contentRoot, "index.html")))
                {
                    var subdirs = new List<string>();
                    foreach (var d in Directory.GetDirectories(stage))
                        if (!Path.GetFileName(d).Equals("__MACOSX", StringComparison.OrdinalIgnoreCase)) subdirs.Add(d);
                    if (subdirs.Count == 1 && File.Exists(Path.Combine(subdirs[0], "index.html")))
                        contentRoot = subdirs[0];
                }
                if (!File.Exists(Path.Combine(contentRoot, "index.html")))
                    throw new InvalidDataException("ZIP 场景包根目录必须包含 index.html。");

                Directory.CreateDirectory(Folder);
                CopyDirectory(contentRoot, dest);
                var item = new Scene { Name = Path.GetFileNameWithoutExtension(source),
                    FileName = id + "/index.html", Strength = 0 };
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

        static void CopyDirectory(string sourceDir, string destDir)
        {
            Directory.CreateDirectory(destDir);
            foreach (var file in Directory.GetFiles(sourceDir))
                File.Copy(file, Path.Combine(destDir, Path.GetFileName(file)), true);
            foreach (var dir in Directory.GetDirectories(sourceDir))
                CopyDirectory(dir, Path.Combine(destDir, Path.GetFileName(dir)));
        }

        public Scene Import(string source)
        {
            string ext = Path.GetExtension(source).ToLowerInvariant();
            if (ext == ".zip") return ImportPackage(source);
            if (ext == ".mp4" || ext == ".mov" || ext == ".webm") return ImportVideo(source, ext);
            if (ext == ".htm" || ext == ".html") return ImportPage(source);
            BitmapSource image;
            using (var stream = File.OpenRead(source)) image = Images.Decode(stream, 3840);
            var item = new Scene { Name = Path.GetFileNameWithoutExtension(source),
                FileName = Guid.NewGuid().ToString("N") + ".jpg" };
            Directory.CreateDirectory(Folder);
            var encoder = new JpegBitmapEncoder { QualityLevel = 94 };
            encoder.Frames.Add(BitmapFrame.Create(image));
            try
            {
                using (var output = File.Create(Path.Combine(Folder, item.FileName))) encoder.Save(output);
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
    }

    sealed partial class Wallpaper : Grid
    {
        readonly Image photo = new Image { Stretch = Stretch.UniformToFill };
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
