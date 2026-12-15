using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace SoundpadApp
{
    public static class Theme
    {
        // Classic White / Light UI Palette
        public static readonly Color BgWindow = Color.FromArgb(241, 243, 246);
        public static readonly Color BgCard = Color.FromArgb(255, 255, 255);
        public static readonly Color BgElevated = Color.FromArgb(248, 250, 252);
        public static readonly Color BgHover = Color.FromArgb(238, 242, 247);
        public static readonly Color BgSelected = Color.FromArgb(224, 234, 255);
        public static readonly Color BorderSubtle = Color.FromArgb(214, 219, 228);

        public static readonly Color TextPrimary = Color.FromArgb(17, 24, 39);
        public static readonly Color TextSecondary = Color.FromArgb(75, 85, 99);
        public static readonly Color TextMuted = Color.FromArgb(107, 114, 128);

        public static readonly Color AccentBlue = Color.FromArgb(37, 99, 235);
        public static readonly Color AccentBlueHover = Color.FromArgb(29, 78, 216);
        public static readonly Color AccentRed = Color.FromArgb(220, 38, 38);
        public static readonly Color AccentRedHover = Color.FromArgb(185, 28, 28);
        public static readonly Color AccentGreen = Color.FromArgb(22, 163, 74);

        public static GraphicsPath CreateRoundedRect(Rectangle bounds, int radius)
        {
            GraphicsPath path = new GraphicsPath();
            int d = radius * 2;
            if (d > bounds.Width) d = bounds.Width;
            if (d > bounds.Height) d = bounds.Height;
            if (d <= 0)
            {
                path.AddRectangle(bounds);
                return path;
            }
            path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    public class RoundedButton : Control
    {
        private bool _hover;
        private bool _pressed;
        private Color _baseColor = Theme.BgElevated;
        private Color _hoverColor = Theme.BgHover;
        private int _radius = 6;

        public Color BaseColor
        {
            get { return _baseColor; }
            set { _baseColor = value; Invalidate(); }
        }

        public Color HoverColor
        {
            get { return _hoverColor; }
            set { _hoverColor = value; Invalidate(); }
        }

        public int CornerRadius
        {
            get { return _radius; }
            set { _radius = value; Invalidate(); }
        }

        public RoundedButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
            ForeColor = Theme.TextPrimary;
            Font = new Font("Segoe UI Semibold", 9.25f);
            Size = new Size(110, 34);
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; _pressed = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _pressed = true; Invalidate(); } base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _pressed = false; Invalidate(); base.OnMouseUp(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            Color bg = _pressed ? ControlPaint.Dark(_baseColor, 0.05f) : (_hover ? _hoverColor : _baseColor);
            Rectangle rect = new Rectangle(0, 0, Width - 1, Height - 1);

            bool isLightBase = (_baseColor == Theme.BgElevated || _baseColor == Theme.BgCard);

            using (GraphicsPath path = Theme.CreateRoundedRect(rect, _radius))
            using (SolidBrush brush = new SolidBrush(bg))
            {
                e.Graphics.FillPath(brush, path);
                if (isLightBase)
                {
                    using (Pen pen = new Pen(Theme.BorderSubtle, 1f))
                        e.Graphics.DrawPath(pen, path);
                }
            }

            Color textCol = isLightBase ? Theme.TextPrimary : Color.White;
            TextRenderer.DrawText(e.Graphics, Text, Font, rect, textCol,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }
    }

    public class ModernSlider : Control
    {
        private int _min = 0;
        private int _max = 200;
        private int _val = 100;
        private bool _dragging;
        private bool _hover;

        public event EventHandler ValueChanged;

        public int Minimum { get { return _min; } set { _min = value; Invalidate(); } }
        public int Maximum { get { return _max; } set { _max = value; Invalidate(); } }
        public int Value
        {
            get { return _val; }
            set
            {
                int clamped = Math.Max(_min, Math.Min(_max, value));
                if (_val != clamped)
                {
                    _val = clamped;
                    Invalidate();
                    if (ValueChanged != null) ValueChanged(this, EventArgs.Empty);
                }
            }
        }

        public ModernSlider()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
            Size = new Size(130, 26);
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                _dragging = true;
                UpdateFromX(e.X);
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_dragging) UpdateFromX(e.X);
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            _dragging = false;
            base.OnMouseUp(e);
        }

        private void UpdateFromX(int x)
        {
            int pad = 8;
            int usable = Math.Max(1, Width - pad * 2);
            double ratio = (double)(x - pad) / usable;
            ratio = Math.Max(0.0, Math.Min(1.0, ratio));
            Value = _min + (int)Math.Round(ratio * (_max - _min));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            int pad = 8;
            int trackH = 5;
            int trackY = (Height - trackH) / 2;
            int trackW = Math.Max(1, Width - pad * 2);

            Rectangle trackRect = new Rectangle(pad, trackY, trackW, trackH);
            using (GraphicsPath tp = Theme.CreateRoundedRect(trackRect, 2))
            using (SolidBrush tb = new SolidBrush(Color.FromArgb(226, 232, 240)))
                e.Graphics.FillPath(tb, tp);

            double ratio = (_max > _min) ? (double)(_val - _min) / (_max - _min) : 0;
            int fillW = (int)(trackW * ratio);
            if (fillW > 0)
            {
                Rectangle fillRect = new Rectangle(pad, trackY, fillW, trackH);
                using (GraphicsPath fp = Theme.CreateRoundedRect(fillRect, 2))
                using (SolidBrush fb = new SolidBrush(Theme.AccentBlue))
                    e.Graphics.FillPath(fb, fp);
            }

            int thumbR = (_hover || _dragging) ? 7 : 6;
            int thumbX = pad + fillW;
            int thumbY = Height / 2;
            using (SolidBrush th = new SolidBrush(Color.White))
            using (Pen thPen = new Pen(Theme.AccentBlue, 2f))
            {
                e.Graphics.FillEllipse(th, thumbX - thumbR, thumbY - thumbR, thumbR * 2, thumbR * 2);
                e.Graphics.DrawEllipse(thPen, thumbX - thumbR, thumbY - thumbR, thumbR * 2, thumbR * 2);
            }
        }
    }

    public class LiveMeterBar : Control
    {
        private float _level;

        public float Level
        {
            get { return _level; }
            set
            {
                float clamped = Math.Max(0f, Math.Min(1f, value));
                if (Math.Abs(_level - clamped) > 0.01f)
                {
                    _level = clamped;
                    Invalidate();
                }
            }
        }

        public LiveMeterBar()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Size = new Size(160, 14);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle rect = new Rectangle(0, 0, Width - 1, Height - 1);
            using (GraphicsPath bgPath = Theme.CreateRoundedRect(rect, 5))
            using (SolidBrush bg = new SolidBrush(Theme.BgElevated))
            using (Pen pen = new Pen(Theme.BorderSubtle, 1f))
            {
                e.Graphics.FillPath(bg, bgPath);
                e.Graphics.DrawPath(pen, bgPath);
            }

            int fillW = (int)((Width - 4) * _level);
            if (fillW > 2)
            {
                Rectangle fillRect = new Rectangle(2, 2, fillW, Height - 4);
                Color barColor = (_level > 0.82f) ? Theme.AccentRed : ((_level > 0.55f) ? Color.FromArgb(234, 179, 8) : Theme.AccentGreen);
                using (GraphicsPath fp = Theme.CreateRoundedRect(fillRect, 3))
                using (SolidBrush fb = new SolidBrush(barColor))
                    e.Graphics.FillPath(fb, fp);
            }
        }
    }

    public class DoubleBufferedPanel : Panel
    {
        public DoubleBufferedPanel()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            UpdateStyles();
        }
    }

    public class DoubleBufferedListBox : ListBox
    {
        public DoubleBufferedListBox()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer, true);
            UpdateStyles();
        }
    }

    public class LightMenuRenderer : ToolStripProfessionalRenderer
    {
        public LightMenuRenderer() : base(new LightColorTable()) { }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = Theme.TextPrimary;
            base.OnRenderItemText(e);
        }
    }

    internal class LightColorTable : ProfessionalColorTable
    {
        public override Color MenuItemSelected { get { return Theme.BgHover; } }
        public override Color MenuItemBorder { get { return Theme.BorderSubtle; } }
        public override Color MenuBorder { get { return Theme.BorderSubtle; } }
        public override Color ToolStripDropDownBackground { get { return Theme.BgCard; } }
        public override Color ImageMarginGradientBegin { get { return Theme.BgElevated; } }
        public override Color ImageMarginGradientMiddle { get { return Theme.BgElevated; } }
        public override Color ImageMarginGradientEnd { get { return Theme.BgElevated; } }
        public override Color SeparatorDark { get { return Theme.BorderSubtle; } }
        public override Color SeparatorLight { get { return Theme.BorderSubtle; } }
    }
}
