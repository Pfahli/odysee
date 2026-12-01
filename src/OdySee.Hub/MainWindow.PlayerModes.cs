using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace OdySee.HubApp
{
    /// <summary>The player's 3D modes, offered by a right click on its 3D icon: detect, 2D, side by side, top / bottom, depth AI.</summary>
    public partial class MainWindow
    {
        private void ShowPlayerModeMenu(OdySee.Convert.StereoConverter conv)
        {
#if HAS_ONNX
            if (conv == null || _playerConv != conv) return;
            string cur = conv.Mode;
            var m = new ContextMenu { Placement = PlacementMode.MousePoint, StaysOpen = false };
            void Add(string mode, string label, string glyph)
            {
                var it = new MenuItem { Header = Lang.T(label), IsCheckable = true, IsChecked = mode == cur,
                    Icon = new TextBlock { Text = glyph, FontFamily = (System.Windows.Media.FontFamily)FindResource("Icons"), FontSize = 15 } };
                it.Click += (_, __) => { conv.RequestMode(mode); Log("player: 3D mode " + mode); };
                m.Items.Add(it);
            }
            Add("Auto", "Detect automatically", "\uE895");
            Add("SBS", "Side by side (3D video)", "\uE8A9");
            Add("TB", "Top / bottom (3D video)", "\uE8A9");
            Add("AI", "2D video · 3D by the depth AI", "\uF158");
            Add("2D", "2D (no 3D)", "\uE7F4");
            m.IsOpen = true;
#endif
        }
    }
}
