using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace Luminous
{
    sealed partial class Wallpaper
    {
        readonly Grid camera = new Grid { RenderTransformOrigin = new Point(.5, .5) };
        readonly Grid world = new Grid { RenderTransformOrigin = new Point(.5, .5) };
        readonly Canvas sparks = new Canvas();
        readonly CenterFillImage illumination = new CenterFillImage();
        LightMap lightMap;
        bool editingLights;
        public BitmapSource ImageSource { get { return photo.Source as BitmapSource; } }
        public bool EditingLights
        {
            set
            {
                if (editingLights == value) return;
                editingLights = value;
                Camera();
            }
        }
        readonly List<Image> pool = new List<Image>();
        readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        readonly Random random = new Random();
        readonly TranslateTransform pan = new TranslateTransform();
        readonly ScaleTransform zoom = new ScaleTransform();
        Scene scene;
        BitmapSource trailImage;
        [DllImport("user32.dll")]
        static extern short GetAsyncKeyState(int key);
        Point? previous;
        bool lastDown;
        bool wasInside;
        int slot;
        LocalPage page;
        public LocalPage Page { get { return page; } }
        MediaTelemetry lastMedia = MediaTelemetry.Empty;
        bool sceneInteractive;
        public Action<SceneSchema> OnSchema;

        void Setup()
        {
            var move = new TransformGroup();
            move.Children.Add(zoom);
            move.Children.Add(pan);
            camera.RenderTransform = move;
            world.Children.Add(photo);
            camera.Children.Add(world);
            Children.Add(camera);
            Children.Add(particles);
            camera.Children.Add(illumination);
            Children.Add(sparks);
            Children.Add(shade);
            timer.Tick += (o, e) => Track();
            Loaded += (o, e) => UpdateTimer();
            Unloaded += (o, e) => timer.Stop();
        }

        void UpdateTimer()
        {
            bool watch = scene != null && !editingLights && (scene.Depth > 0 || scene.Trail > 0 || sceneInteractive);
            timer.Interval = TimeSpan.FromMilliseconds(sceneInteractive ? 16 : 33);
            timer.IsEnabled = watch && !suspended && IsLoaded;
        }

        void Configure(Scene next)
        {
            if (scene == null || next.Trail != scene.Trail)
            {
                foreach (var spark in pool) sparks.Children.Remove(spark);
                pool.Clear();
                slot = 0;
                trailImage = next.Trail == 0 ? null : Images.Resource("trail" + (next.Trail-1) + ".png",96);
            }
            if (scene == null || next.FileName != scene.FileName || next.Vivify != scene.Vivify)
            {
                sceneInteractive = false;
                if (page != null)
                {
                    page.Dispose();
                    camera.Children.Remove(page);
                    page = null;
                }
                if (next.Dynamic)
                {
                    int mode = next.Video ? 1 : next.VivifiedPhoto ? 2 : 0;
                    page = new LocalPage(next.FileName, mode);
                    page.SetQuality(renderPrefs.SafeFps(), renderPrefs.QualityScale());
                    page.SetProps(next.Props);
                    page.SendMedia(lastMedia);
                    page.OnSchema = schema => {
                        sceneInteractive = schema != null && schema.Interactive;
                        UpdateTimer();
                        if (OnSchema != null) OnSchema(schema);
                    };
                    camera.Children.Insert(1, page);
                    page.Pause(suspended);
                }
                else if (OnSchema != null)
                {
                    OnSchema(new SceneSchema());
                }
            }
            else if (page != null)
            {
                page.SetProps(next.Props);
            }
            scene = next.Copy();
            Camera();
        }

        void Camera()
        {
            zoom.ScaleX = zoom.ScaleY = editingLights ? 1 : 1 + scene.Depth * .0015;
            pan.X = pan.Y = 0;
            previous = null;
            UpdateTimer();
        }

        void Relight(bool changedImage)
        {
            if (changedImage || scene.Points.Count == 0) lightMap = null;
            if (scene.Points.Count == 0)
            {
                illumination.Source = null;
                return;
            }
            if (ActualWidth < 1 || ActualHeight < 1) return;
            if (lightMap == null) lightMap = new LightMap(ImageSource,ActualWidth,ActualHeight);
            illumination.StretchToFill = scene.Dynamic;
            illumination.Source = lightMap.Illuminate(scene.Points);
        }

        void Track()
        {
            if (!IsLoaded || PresentationSource.FromVisual(this) == null) return;
            var cursor = Forms.Cursor.Position;
            Point p = PointFromScreen(new Point(cursor.X, cursor.Y));
            bool inside = new Rect(RenderSize).Contains(p);
            short keyState = GetAsyncKeyState(0x01);
            bool down = inside && (((keyState & 0x8000) != 0) || (((keyState & 0x0001) != 0) && !lastDown));
            // previous doubles as the trail anchor and is cleared while outside;
            // compare nullable state separately so a pointer resting outside a
            // screen no longer sends an inactive IPC frame on every tick.
            bool moved = inside ? (previous == null || previous.Value != p) : previous != null;
            if (!moved && down == lastDown && inside == wasInside) return;
            lastDown = down;
            wasInside = inside;
            if (!inside)
            {
                if (previous != null)
                {
                    previous = null;
                    pan.X = pan.Y = 0;
                }
                if (page != null && (scene.Depth > 0 || sceneInteractive)) page.SendPointer(0.5, 0.5, false, false);
                return;
            }
            if (page != null && (scene.Depth > 0 || sceneInteractive) && ActualWidth > 1 && ActualHeight > 1)
                page.SendPointer(p.X / ActualWidth, p.Y / ActualHeight, true, down);
            pan.X = (ActualWidth / 2 - p.X) * scene.Depth * .0014;
            pan.Y = (ActualHeight / 2 - p.Y) * scene.Depth * .0014;
            if (previous.HasValue && trailImage != null)
            {
                var delta = p - previous.Value;
                double size = ActualHeight * (.025 + scene.TrailSize * .0011);
                int count = Math.Min(5, 1 + (int)(delta.Length / Math.Max(1, size * .29)));
                for (int i = 1; i <= count; i++) Emit(previous.Value + delta * i / count, size);
            }
            previous = p;
        }

        void Emit(Point point, double size)
        {
            Image spark;
            if (pool.Count < 52)
            {
                spark = new Image { Source = trailImage, RenderTransformOrigin = new Point(.5, .5), Opacity = 0 };
                pool.Add(spark);
                sparks.Children.Add(spark);
            }
            else
            {
                spark = pool[slot];
                slot = (slot+1) % pool.Count;
            }
            spark.Width = spark.Height = size;
            Canvas.SetLeft(spark, point.X - size/2);
            Canvas.SetTop(spark, point.Y - size/2);
            var duration = TimeSpan.FromSeconds(.14 + scene.Length * .012);
            var group = new TransformGroup();
            var scale = new ScaleTransform();
            group.Children.Add(scale);
            bool ring = scene.Trail == 3;
            var shrink = new DoubleAnimation(ring ? .1 : 1, ring ? 1.7 : .05, duration);
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, shrink);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, shrink);
            if (scene.Trail == 4)
            {
                var move = new TranslateTransform();
                group.Children.Add(move);
                move.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, (random.NextDouble()*2-1)*size, duration));
                move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, (random.NextDouble()*2-1)*size, duration));
            }
            spark.RenderTransform = group;
            spark.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, duration));
        }

        void Breathe(Animatable target, DependencyProperty key, double low, double high, double duration, double phase)
        {
            var animation = new DoubleAnimation(low, high, TimeSpan.FromSeconds(duration)) {
                AutoReverse = true, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            };
            Loop(target, key, animation, phase*duration*2);
        }

        public void Dispose()
        {
            timer.Stop();
            Clear();
            if (page != null) page.Dispose();
        }

        static readonly List<string[]> Subjects = new List<string[]>(Images.Catalog("motion.csv"));

        void Pass(Border plane, ImageBrush brush, double dx, double dy, double seconds,
                  double alpha, double phase, bool ripple)
        {
            var duration = TimeSpan.FromSeconds(seconds);
            double offset = phase*seconds;
            var fade = new DoubleAnimationUsingKeyFrames { Duration = duration };
            fade.KeyFrames.Add(new LinearDoubleKeyFrame(0,KeyTime.FromPercent(0)));
            fade.KeyFrames.Add(new LinearDoubleKeyFrame(alpha,KeyTime.FromPercent(.13)));
            fade.KeyFrames.Add(new LinearDoubleKeyFrame(ripple ? 0 : alpha,KeyTime.FromPercent(ripple ? .8 : .87)));
            fade.KeyFrames.Add(new LinearDoubleKeyFrame(0,KeyTime.FromPercent(1)));
            Loop(brush,Brush.OpacityProperty,fade,offset);
            if (ripple)
            {
                var expand = new ScaleTransform();
                plane.RenderTransformOrigin = new Point(.5,.5);
                plane.RenderTransform = expand;
                Loop(expand,ScaleTransform.ScaleXProperty,new DoubleAnimation(.12,1,duration),offset);
                Loop(expand,ScaleTransform.ScaleYProperty,new DoubleAnimation(.12,1,duration),offset);
                return;
            }
            var shift = (TranslateTransform)plane.RenderTransform;
            Loop(shift,TranslateTransform.XProperty,new DoubleAnimation(-dx,dx,duration),offset);
            Loop(shift,TranslateTransform.YProperty,new DoubleAnimation(-dy,dy,duration),offset);
        }

        void Loop(Animatable target, DependencyProperty property, AnimationTimeline animation, double offset)
        {
            animation.RepeatBehavior = RepeatBehavior.Forever;
            animation.BeginTime = TimeSpan.FromSeconds(-offset);
            Timeline.SetDesiredFrameRate(animation, Math.Min(60, renderPrefs.SafeFps()));
            var clock = animation.CreateClock();
            target.ApplyAnimationClock(property,clock);
            clocks.Add(clock);
        }

        void Landscape()
        {
            while (world.Children.Count > 1) world.Children.RemoveAt(1);
            if (scene == null || !Images.Builtins.Exists(item => item.FileName == scene.FileName)) return;
            var stage = new Canvas();
            world.Children.Add(stage);
            double scale = Math.Max(ActualWidth/1536,ActualHeight/864);
            var culture = System.Globalization.CultureInfo.InvariantCulture;
            foreach (var row in Subjects)
            {
                if (row[0] != scene.FileName) continue;
                var numbers = new double[10];
                for (int i=0; i<numbers.Length; i++)
                    numbers[i] = double.Parse(row[i+2],culture);
                double phase = double.Parse(row[13],culture);
                double vertical = double.Parse(row[14],culture);
                var shift = new TranslateTransform();
                var brush = new ImageBrush(Images.Resource(row[1]+".png",ActualWidth <= 520 ? 900 : 2048));
                var plane = new Border { Background = brush, RenderTransform = shift,
                    Width = numbers[2]*scale, Height = numbers[3]*scale };
                Canvas.SetLeft(plane,ActualWidth/2+(numbers[0]-768)*scale);
                Canvas.SetTop(plane,ActualHeight/2+(numbers[1]-432)*scale);
                stage.Children.Add(plane);
                double dx = numbers[4]*scale, dy = numbers[5]*scale, seconds = numbers[6];
                double low = numbers[7], high = numbers[8], pulse = numbers[9];
                if (row[12] != "sway")
                {
                    Pass(plane,brush,dx,dy,seconds,high,phase,row[12] == "ripple");
                    continue;
                }
                if (pulse > 0) Breathe(brush,Brush.OpacityProperty,low,high,pulse,phase);
                if (dx != 0) Breathe(shift,TranslateTransform.XProperty,-dx,dx,seconds,phase);
                if (dy != 0) Breathe(shift,TranslateTransform.YProperty,-dy,dy,vertical,phase);
            }
        }
    }
}
