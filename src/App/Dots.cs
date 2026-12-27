using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace Wp81Signer
{
    /// <summary>Бегущие точки, которыми телефон показывает, что занят.</summary>
    public sealed class Dots : Canvas
    {
        const double Cycle = 3.2;

        public Dots()
        {
            ClipToBounds = true;
            Visibility = Visibility.Hidden;
        }

        public void Start()
        {
            Children.Clear();
            Visibility = Visibility.Visible;
            for (int i = 0; i < 5; i++)
            {
                var place = new TranslateTransform(-8, 0);
                Children.Add(new Rectangle { Width = 4, Height = 4, Fill = Brushes.White, RenderTransform = place });
                var run = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(Cycle), RepeatBehavior = RepeatBehavior.Forever };
                // Точка быстро выезжает, медленно проходит середину и быстро уезжает.
                Add(run, i * 0.16, -8, 0, 0, 1, 1);
                Add(run, i * 0.16 + 0.7, ActualWidth * 0.40, 0.1, 0.6, 0.3, 1);
                Add(run, i * 0.16 + 1.6, ActualWidth * 0.60, 0, 0, 1, 1);
                Add(run, i * 0.16 + 2.3, ActualWidth + 8, 0.7, 0, 0.9, 0.4);
                place.BeginAnimation(TranslateTransform.XProperty, run);
            }
        }

        public void Stop()
        {
            Children.Clear();
            Visibility = Visibility.Hidden;
        }

        static void Add(DoubleAnimationUsingKeyFrames run, double time, double value, double x1, double y1, double x2, double y2) =>
            run.KeyFrames.Add(new SplineDoubleKeyFrame(value, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(time)), new KeySpline(x1, y1, x2, y2)));
    }
}
