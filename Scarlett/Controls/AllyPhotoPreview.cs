using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Scarlett.Models;
using Scarlett.Services;
using System;
using System.Collections.Generic;
using System.Text.Json;
using Windows.UI;

namespace Scarlett.Controls
{
    internal static class AllyPhotoPreview
    {
        private const double Width = DevicePhotos.Width, Height = DevicePhotos.Height;

        internal static Uri PhotoUri(string boardPrefix, string view) => DevicePhotos.Uri(boardPrefix, view);

        /// <summary>True once this device picture has been downloaded (see <see cref="DevicePhotos"/>).</summary>
        internal static bool HasPhoto(string boardPrefix, string view) => DevicePhotos.IsReady(boardPrefix, view);

        public static FrameworkElement Create(string boardPrefix, GamepadInputId? selected, ISet<GamepadInputId> mapped,
            string? buttonName, string? key, Func<FrameworkElement> fallback)
        {
            string view = selected switch
            {
                GamepadInputId.LB or GamepadInputId.RB or GamepadInputId.LT or GamepadInputId.RT => "top",
                GamepadInputId.BackLeft or GamepadInputId.BackRight => "back",
                _ => "front",
            };
            if (DevicePhotos.Buttons(boardPrefix, view) is not { } buttons) return fallback();

            var root = new Grid { IsHitTestVisible = false };
            if (DevicePhotos.IsReady(boardPrefix, view))
            {
                root.Children.Add(Photo(boardPrefix, view, buttons, selected, mapped, buttonName, key, root, fallback));
                return root;
            }

            // Not downloaded yet: show the drawing now and switch to the picture when it arrives.
            root.Children.Add(fallback());
            root.Loaded += ShowWhenDownloaded;
            return root;

            async void ShowWhenDownloaded(object sender, RoutedEventArgs args)
            {
                root.Loaded -= ShowWhenDownloaded;
                if (!await DevicePhotos.EnsureAsync(boardPrefix, view) || root.XamlRoot == null) return;
                root.Children.Clear();
                root.Children.Add(Photo(boardPrefix, view, buttons, selected, mapped, buttonName, key, root, fallback));
            }
        }

        private static FrameworkElement Photo(string boardPrefix, string view, JsonElement buttons, GamepadInputId? selected,
            ISet<GamepadInputId> mapped, string? buttonName, string? key, Grid root, Func<FrameworkElement> fallback)
        {
            var content = new StackPanel { Width = Width, Spacing = 10 };
            var photo = new Grid { Width = Width, Height = Height };
            var image = new Image { Stretch = Stretch.Fill };
            var overlay = new Canvas { Visibility = Visibility.Collapsed };
            photo.Children.Add(image);
            photo.Children.Add(overlay);
            content.Children.Add(photo);

            foreach (var id in mapped)
                if (id != selected) AddHighlight(overlay, buttons, id, selected: false);
            if (selected is { } input)
            {
                AddHighlight(overlay, buttons, input, selected: true);
                content.Children.Add(new TextBlock
                {
                    Text = buttonName ?? input.ToString(),
                    FontSize = 23,
                    FontWeight = FontWeights.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                });
                content.Children.Add(ControllerMapPreview.KeyCap(key, 28, 72, 46));
            }

            image.ImageOpened += (_, _) => overlay.Visibility = Visibility.Visible;
            image.ImageFailed += (_, e) =>
            {
                DebugLogger.Log($"[Controller] device picture failed: {e.ErrorMessage}");
                root.Children.Clear();
                root.Children.Add(fallback());
            };
            image.Source = new BitmapImage(PhotoUri(boardPrefix, view));
            return content;
        }

        /// <summary>A ring on a button of the picture: bold for the selected one, faint for a mapped one. Also used by the Controller panel.</summary>
        internal static void AddHighlight(Canvas overlay, JsonElement buttons, GamepadInputId id, bool selected)
        {
            if (!buttons.TryGetProperty(id.ToString(), out var center)) return;
            double radius = center[2].GetDouble();
            var marker = new Grid { Width = radius * 2, Height = radius * 2 };
            if (selected)
                marker.Children.Add(new Ellipse { Stroke = Brush(150, 0, 0, 0), StrokeThickness = 10 });
            marker.Children.Add(new Ellipse
            {
                Stroke = Brush(selected ? (byte)255 : (byte)180, 132, 224, 140),
                Fill = Brush(selected ? (byte)56 : (byte)15, 132, 224, 140),
                StrokeThickness = selected ? 5 : 2,
            });
            Canvas.SetLeft(marker, center[0].GetDouble() - radius);
            Canvas.SetTop(marker, center[1].GetDouble() - radius);
            overlay.Children.Add(marker);
        }

        private static SolidColorBrush Brush(byte a, byte r, byte g, byte b) =>
            new(Color.FromArgb(a, r, g, b));
    }
}
