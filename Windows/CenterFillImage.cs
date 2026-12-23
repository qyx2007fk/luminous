using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Luminous
{
    // WPF's built-in Image with Stretch=UniformToFill anchors overflow at the
    // top-left. macOS CoreAnimation's resizeAspectFill and CSS
    // object-fit:cover both center the crop. This small Grid wraps a normal
    // WPF Image at its computed cover size and lets normal layout center it
    // inside a clipping viewport (portrait photos, non-native aspect ratios).
    sealed class CenterFillImage : Grid
    {
        public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
            "Source", typeof(ImageSource), typeof(CenterFillImage),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender,
                (d, e) => ((CenterFillImage)d).inner.Source = (ImageSource)e.NewValue));

        readonly Image inner = new Image
        {
            Stretch = Stretch.Fill,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        bool stretchToFill;

        public ImageSource Source
        {
            get { return (ImageSource)GetValue(SourceProperty); }
            set { SetValue(SourceProperty, value); }
        }

        public bool StretchToFill
        {
            get { return stretchToFill; }
            set
            {
                if (stretchToFill == value) return;
                stretchToFill = value;
                InvalidateMeasure();
            }
        }

        public CenterFillImage()
        {
            ClipToBounds = true;
            SnapsToDevicePixels = true;
            RenderOptions.SetBitmapScalingMode(inner, BitmapScalingMode.HighQuality);
            Children.Add(inner);
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            ImageSource src = Source;
            if (src == null) return new Size(0, 0);
            double w = Math.Max(1.0, src.Width), h = Math.Max(1.0, src.Height);
            if (!double.IsInfinity(availableSize.Width)) w = Math.Min(w, Math.Max(0.0, availableSize.Width));
            if (!double.IsInfinity(availableSize.Height)) h = Math.Min(h, Math.Max(0.0, availableSize.Height));
            return new Size(w, h);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            ImageSource src = Source;
            if (src != null && finalSize.Width > 0 && finalSize.Height > 0)
            {
                if (stretchToFill)
                {
                    inner.Width = finalSize.Width;
                    inner.Height = finalSize.Height;
                }
                else
                {
                    double iw = Math.Max(1.0, src.Width), ih = Math.Max(1.0, src.Height);
                    double scale = Math.Max(finalSize.Width / iw, finalSize.Height / ih);
                    inner.Width = iw * scale;
                    inner.Height = ih * scale;
                }
            }
            return base.ArrangeOverride(finalSize);
        }
    }
}
