using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace BedrockLauncher.Handlers
{
    /// <summary>
    /// Hand-drawn pixel-art icons for the seasonal sidebar toggles,
    /// in the official launcher's blocky style. No emoji, no external
    /// assets: each icon is a 16x16 pixel map rendered as crisp
    /// rectangles (nearest-neighbour look at any size).
    /// </summary>
    internal sealed class SeasonalIcon : FrameworkElement
    {
        public enum Kind { Snowflake, JackOLantern, Potato, Cake }

        private readonly string[] _map;
        private readonly Dictionary<char, Brush> _palette;

        public SeasonalIcon(Kind kind, double size = 26)
        {
            Width = size;
            Height = size;
            Margin = new Thickness(2, 0, 12, 0);
            VerticalAlignment = VerticalAlignment.Center;
            SnapsToDevicePixels = true;
            switch (kind)
            {
                case Kind.JackOLantern:
                    _map = JackMap; _palette = JackPalette; break;
                case Kind.Potato:
                    _map = PotatoMap; _palette = PotatoPalette; break;
                case Kind.Cake:
                    _map = CakeMap; _palette = CakePalette; break;
                default:
                    _map = SnowMap; _palette = SnowPalette; break;
            }
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            double cell = System.Math.Min(Width, Height) / 16.0;
            for (int y = 0; y < _map.Length; y++)
            {
                string row = _map[y];
                for (int x = 0; x < row.Length; x++)
                {
                    char c = row[x];
                    if (c == '.' || !_palette.TryGetValue(c, out Brush brush)) continue;
                    // Slight overlap avoids hairline gaps between cells.
                    dc.DrawRectangle(brush, null,
                        new Rect(x * cell, y * cell, cell + 0.4, cell + 0.4));
                }
            }
        }

        private static Brush B(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }

        // Snowflake: white core, pale ice-blue shading, six arms with
        // pixel branches like the official WINTER icon.
        private static readonly string[] SnowMap =
        {
            ".......ww.......",
            "......wiiw......",
            "..w....ww....w..",
            "...w..wiiw..w...",
            "....w.ww.ww.w...",
            ".w...wiiiiw...w.",
            "..ww.wiwwiw.ww..",
            "...wwwiiiiwww...",
            ".wwwwiwwwwiwwww.",
            "...wwwiiiiwww...",
            "..ww.wiwwiw.ww..",
            ".w...wiiiiw...w.",
            "....w.ww.ww.w...",
            "...w..wiiw..w...",
            "..w....ww....w..",
            "......wiiw......",
        };
        private static readonly Dictionary<char, Brush> SnowPalette =
            new Dictionary<char, Brush>
            {
                ['w'] = B(0xFF, 0xFF, 0xFF),
                ['i'] = B(0xA8, 0xD8, 0xF0),
            };

        // Carved pumpkin: orange block, darker ribs, glowing face,
        // green stem.
        private static readonly string[] JackMap =
        {
            ".......gg.......",
            "......gggg......",
            "....oooooooo....",
            "..ooOooooooOoo..",
            ".oOooooooooooOo.",
            ".oooooooooooooo.",
            "oooyyooooooyyooo",
            "ooyyyooooooyyyoo",
            "ooooooooooooooOo",
            "oooyooooooooyooo",
            "oooyyyoyyyoyyyoo",
            ".oooyyyyyyyyyoo.",
            ".oooooooooooooo.",
            "..ooOooooooOoo..",
            "....oooooooo....",
            "................",
        };
        private static readonly Dictionary<char, Brush> JackPalette =
            new Dictionary<char, Brush>
            {
                ['o'] = B(0xE0, 0x7B, 0x1A),
                ['O'] = B(0xB8, 0x5A, 0x10),
                ['y'] = B(0xFF, 0xD9, 0x3D),
                ['g'] = B(0x4E, 0x7A, 0x2A),
            };

        // Potato: tan block with darker spots and a pale highlight.
        private static readonly string[] PotatoMap =
        {
            "................",
            ".....pppppp.....",
            "...ppPPPPPPpp...",
            "..pPPPPPPPPPPp..",
            ".pPPddPPPPPPPPp.",
            ".pPPPPPPPPddPPp.",
            "pPPPPPPPPPPPPPPp",
            "pPdPPPPPPPPPPPPp",
            "pPPPPPPddPPPPPPp",
            ".pPPPPPPPPPPPdPp",
            ".pPPdPPPPPPPPPPp",
            "..pPPPPPPPPPPp..",
            "...ppPPPPPPpp...",
            ".....pppppp.....",
            "................",
            "................",
        };
        private static readonly Dictionary<char, Brush> PotatoPalette =
            new Dictionary<char, Brush>
            {
                ['p'] = B(0xB8, 0x8A, 0x4E),
                ['P'] = B(0xD9, 0xB3, 0x6E),
                ['d'] = B(0x8A, 0x63, 0x33),
            };

        // Anniversary cake: white icing, red cherries, sponge layers.
        private static readonly string[] CakeMap =
        {
            "................",
            "...r....r....r..",
            "..rrr..rrr..rrr.",
            "..wwwwwwwwwwwww.",
            ".wwwwwwwwwwwwww.",
            ".wwrwwwwrwwwwrw.",
            ".ssssssssssssss.",
            ".sSSSSSSSSSSSSs.",
            ".ssssssssssssss.",
            ".wwwwwwwwwwwwww.",
            ".sSSSSSSSSSSSSs.",
            ".ssssssssssssss.",
            "..bbbbbbbbbbbb..",
            ".bbbbbbbbbbbbbb.",
            "................",
            "................",
        };
        private static readonly Dictionary<char, Brush> CakePalette =
            new Dictionary<char, Brush>
            {
                ['w'] = B(0xF5, 0xF5, 0xF5),
                ['r'] = B(0xD9, 0x2B, 0x2B),
                ['s'] = B(0xE8, 0xC8, 0x7A),
                ['S'] = B(0xC9, 0x9E, 0x52),
                ['b'] = B(0x8A, 0x8A, 0x8A),
            };
    }
}
