using System;
using System.Drawing;
using System.Windows.Forms;

namespace SteamToolbox.UI
{
    /// <summary>统一外观：浅色、低饱和、无渐变、无图标墙。</summary>
    public static class Theme
    {
        public static readonly Color Bg = Color.FromArgb(0xF5, 0xF6, 0xF8);
        public static readonly Color Card = Color.White;
        public static readonly Color Border = Color.FromArgb(0xE3, 0xE6, 0xEA);
        public static readonly Color Text = Color.FromArgb(0x1F, 0x23, 0x28);
        public static readonly Color TextSub = Color.FromArgb(0x6B, 0x72, 0x80);
        public static readonly Color Accent = Color.FromArgb(0x2F, 0x6F, 0xEB);

        public static readonly Color Ok = Color.FromArgb(0x1A, 0x7F, 0x37);
        public static readonly Color Bad = Color.FromArgb(0xB4, 0x23, 0x18);
        public static readonly Color Undetermined = Color.FromArgb(0x8A, 0x6D, 0x00);
        public static readonly Color NotApplicable = Color.FromArgb(0x6B, 0x72, 0x80);
        public static readonly Color Busy = Color.FromArgb(0x09, 0x69, 0xDA);

        public static readonly Font H1 = new Font("Microsoft YaHei UI", 14f, FontStyle.Bold);
        public static readonly Font H2 = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Bold);
        public static readonly Font Body = new Font("Microsoft YaHei UI", 9f);
        public static readonly Font Mono = new Font("Consolas", 9f);

        public static Label Title(string text)
        {
            return new Label { Text = text, Font = H1, ForeColor = Text, AutoSize = true, Margin = new Padding(0, 0, 0, 12) };
        }

        public static Label Sub(string text)
        {
            return new Label { Text = text, Font = Body, ForeColor = TextSub, AutoSize = true, MaximumSize = new Size(760, 0), Margin = new Padding(0, 0, 0, 8) };
        }

        public static Panel CardPanel()
        {
            return new Panel
            {
                BackColor = Card,
                Padding = new Padding(16),
                Margin = new Padding(0, 0, 0, 12),
                Dock = DockStyle.Top
            };
        }

        public static Color ColorFor(ConformanceColor c)
        {
            switch (c)
            {
                case ConformanceColor.Ok: return Ok;
                case ConformanceColor.Bad: return Bad;
                case ConformanceColor.Undetermined: return Undetermined;
                case ConformanceColor.Busy: return Busy;
                default: return NotApplicable;
            }
        }
    }

    public enum ConformanceColor { Ok, Bad, Undetermined, Busy, NotApplicable }

    /// <summary>扁平按钮，避免系统默认的 3D 边框破坏版式。</summary>
    public sealed class FlatButton : Button
    {
        public FlatButton()
        {
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderColor = Theme.Border;
            FlatAppearance.BorderSize = 1;
            BackColor = Color.White;
            ForeColor = Theme.Text;
            Font = Theme.Body;
            Height = 32;
            Padding = new Padding(10, 0, 10, 0);
            AutoSize = false;
            Margin = new Padding(0, 0, 8, 0);
            Cursor = Cursors.Hand;
        }
    }
}
