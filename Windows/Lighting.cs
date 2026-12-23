using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Luminous
{
    public sealed class PointLight
    {
        public double X = .5, Y = .5;
        public int Tone = 1, Power = 65, Reach = 55;
        public bool Matches(PointLight other)
        {
            return X == other.X && Y == other.Y && Tone == other.Tone &&
                   Power == other.Power && Reach == other.Reach;
        }

        public PointLight Copy() { return (PointLight)MemberwiseClone(); }
        public bool Valid()
        {
            return X >= 0 && X <= 1 && Y >= 0 && Y <= 1 && Tone >= 1 && Tone <= 4
                && Power >= 0 && Power <= 100 && Reach >= 0 && Reach <= 100;
        }
    }

    sealed class LightEditor : Canvas
    {
        public int Selected;
        public Action Changed;
        public Action Moved;
        Scene scene;
        Rect imageRect;
        public LightEditor()
        {
            Background = Brushes.Transparent;
            Cursor = Cursors.Cross;
            MouseLeftButtonDown += Begin;
            MouseMove += (o,e) => { if (IsMouseCaptured) MovePoint(e.GetPosition(this)); };
            MouseLeftButtonUp += (o,e) => ReleaseMouseCapture();
        }

        Point Center(PointLight light)
        {
            return new Point(imageRect.Left + light.X * imageRect.Width, imageRect.Top + light.Y * imageRect.Height);
        }

        void Begin(object sender, MouseButtonEventArgs e)
        {
            Point p = e.GetPosition(this);
            int hit = scene.Points.FindLastIndex(light => (Center(light)-p).Length < 15);
            if (hit < 0 && scene.Points.Count == 4) return;
            CaptureMouse();
            if (hit >= 0)
            {
                Selected = hit;
                Changed();
                return;
            }
            Selected = scene.Points.Count;
            scene.Points.Add(new PointLight());
            SetPosition(p);
            Changed();
        }

        void SetPosition(Point p)
        {
            var source = scene.Points[Selected];
            double w = Math.Max(22, ActualWidth), h = Math.Max(22, ActualHeight);
            double x = (Math.Max(11, Math.Min(w - 11, p.X)) - imageRect.Left) / imageRect.Width;
            double y = (Math.Max(11, Math.Min(h - 11, p.Y)) - imageRect.Top) / imageRect.Height;
            source.X = Math.Max(0, Math.Min(1, x));
            source.Y = Math.Max(0, Math.Min(1, y));
        }

        void MovePoint(Point p)
        {
            SetPosition(p);
            var source = scene.Points[Selected];
            var marker = Children[Selected + 1];
            var position = Center(source);
            SetLeft(marker,position.X-12);
            SetTop(marker,position.Y-12);
            Moved();
        }

        public void Show(Scene next, BitmapSource image)
        {
            scene = next;
            Selected = Math.Max(0, Math.Min(Selected, scene.Points.Count-1));
            double vw = ActualWidth > 1 ? ActualWidth : 520;
            double vh = ActualHeight > 1 ? ActualHeight : 292;
            imageRect = new Rect(0, 0, vw, vh);
            if (image != null && !scene.Dynamic)
            {
                double scale = Math.Max(vw / image.PixelWidth, vh / image.PixelHeight);
                double w = image.PixelWidth * scale, h = image.PixelHeight * scale;
                imageRect = new Rect((vw - w) / 2, (vh - h) / 2, w, h);
            }
            Children.Clear();
            var hint = new Border {
                CornerRadius = new CornerRadius(7), Background = new SolidColorBrush(Color.FromArgb(155,0,0,0)),
                Padding = new Thickness(10,4,10,4),
                Child = new TextBlock { FontSize = 12, Text = "点击添加光源 · 拖动定位    " + scene.Points.Count + "/4" }
            };
            SetLeft(hint,10);
            SetTop(hint,10);
            Children.Add(hint);
            for (int i = 0; i < scene.Points.Count; i++)
            {
                var p = Center(scene.Points[i]);
                var marker = new Border {
                    Width = 24, Height = 24, CornerRadius = new CornerRadius(12),
                    BorderThickness = new Thickness(i == Selected ? 3 : 1),
                    BorderBrush = i == Selected ? Brushes.Aquamarine : Brushes.White,
                    Background = new SolidColorBrush(Color.FromArgb(180,0,0,0)),
                    Child = new TextBlock { Text = (i+1).ToString(), FontSize = 12,
                        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                };
                SetLeft(marker,p.X-12);
                SetTop(marker,p.Y-12);
                Children.Add(marker);
            }
        }
    }

    // Build a static relief map at editing resolution. Only light changes
    // require shading, so desktop playback does no per-frame pixel work.
    sealed class LightMap
    {
        readonly int width, height;
        readonly float[] relief;
        static readonly double[][] Tint = {
            new[] { 1, .71, .34 }, new[] { .30, .83, 1 }, new[] { .78, .41, 1 }, new[] { 1, .97, .87 }
        };

        public LightMap(BitmapSource image, double viewWidth, double viewHeight)
        {
            double w = image == null ? viewWidth : image.PixelWidth;
            double h = image == null ? viewHeight : image.PixelHeight;
            double scale = Math.Min(1, (viewWidth <= 520 ? 512 : 1024)/Math.Max(w,h));
            width = Math.Max(1,(int)(w*scale));
            height = Math.Max(1,(int)(h*scale));
            relief = new float[width*height];
            if (image == null)
            {
                for (int i=0; i<relief.Length; i++) relief[i] = .5f;
                return;
            }
            var pixels = new byte[width*height];
            var scaled = new TransformedBitmap(image, new ScaleTransform(width/w, height/h));
            var gray = new FormatConvertedBitmap(scaled, PixelFormats.Gray8, null, 0);
            gray.CopyPixels(pixels,width,0);
            for (int i=0; i<relief.Length; i++) relief[i] = pixels[i]/255f;
        }

        public BitmapSource Illuminate(List<PointLight> sources)
        {
            var pixels = new byte[width*height*4];
            foreach (var light in sources)
                if (light.Power > 0) Paint(light,pixels);
            var result = BitmapSource.Create(width,height,96,96,PixelFormats.Pbgra32,null,pixels,width*4);
            result.Freeze();
            return result;
        }

        void Paint(PointLight light, byte[] pixels)
        {
            double cx = light.X*width, cy = light.Y*height;
            double radius = Math.Max(1, Math.Min(width,height)*(.12+light.Reach*.0078));
            double power = light.Power/100.0;
            var tint = Tint[light.Tone-1];
            int left = Math.Max(0,(int)(cx-radius)), right = Math.Min(width,(int)(cx+radius)+1);
            int top = Math.Max(0,(int)(cy-radius)), bottom = Math.Min(height,(int)(cy+radius)+1);
            for (int y=top; y<bottom; y++)
            {
                double dy = (cy-y)/radius;
                for (int x=left; x<right; x++)
                {
                    double dx = (cx-x)/radius;
                    double d2 = dx*dx+dy*dy;
                    if (d2 >= 1) continue;
                    int i = y*width+x;
                    double nx = (relief[y*width+Math.Max(0,x-1)]-relief[y*width+Math.Min(width-1,x+1)])*4;
                    double ny = (relief[Math.Max(0,y-1)*width+x]-relief[Math.Min(height-1,y+1)*width+x])*4;
                    double normal = Math.Sqrt(1+nx*nx+ny*ny);
                    double length = Math.Sqrt(d2+.0625);
                    double incidence = Math.Max(0,(nx*dx+ny*dy+.25)/(length*normal));
                    double halfZ = .25+length;
                    double spec = Math.Max(0,(nx*dx+ny*dy+halfZ)/(Math.Sqrt(d2+halfZ*halfZ)*normal));
                    double falloff = power*(1-d2)*(1-d2)/(1+7*d2);
                    double diffuse = incidence*(.46+relief[i]*.86);
                    double shine = Math.Pow(spec,22)*.42+.88/(1+940*d2);
                    double energy = falloff*(.23+diffuse+shine);
                    double alpha = Math.Min(.94,energy/(.62+energy));
                    double hot = Math.Min(1,shine*.85);
                    int offset = i*4;
                    for (int c=0; c<3; c++)
                    {
                        double lit = tint[2-c]+(1-tint[2-c])*hot;
                        pixels[offset+c] = (byte)(lit*255*alpha+pixels[offset+c]*(1-alpha));
                    }
                    pixels[offset+3] = (byte)(255*alpha+pixels[offset+3]*(1-alpha));
                }
            }
        }
    }
}
