using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Scarlett.Services.Library;

namespace Scarlett.Controls
{
    /// <summary>
    /// The focus ring of an emulated game's cartridge or case: a line that follows its outline instead of a rectangle.
    /// Lay it over the tile's image at the same size; it scales with it.
    /// </summary>
    internal sealed class CartridgeRing
    {
        private const double Thickness = 3; // on screen, like the rectangular ring
        private readonly Path _path = new() { Stroke = new SolidColorBrush(Colors.White), StrokeLineJoin = PenLineJoin.Round };
        private readonly Canvas _canvas = new();
        private CartridgeTemplate? _template;

        public Viewbox Element { get; }

        public CartridgeRing()
        {
            _canvas.Children.Add(_path);
            Element = new Viewbox { Stretch = Stretch.Fill, Child = _canvas, IsHitTestVisible = false, Opacity = 0 };
        }

        /// <summary>Draw the ring for a template whose drawing will be shown <paramref name="shownWidth"/> wide.</summary>
        public void Show(CartridgeTemplate template, double shownWidth)
        {
            if (_template != template)
            {
                _template = template;
                _canvas.Width = template.Width;
                _canvas.Height = template.Height;
                _path.Data = (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), template.Ring);
            }
            // The Viewbox scales the line with the drawing: make it as thick as it should end up.
            if (shownWidth > 0) _path.StrokeThickness = Thickness * template.Width / shownWidth;
        }
    }
}
