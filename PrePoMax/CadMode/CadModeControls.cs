// PrePoMax - Copyright (C) 2016-2026 Matej Borovinšek
//
// Licensed under the terms defined in the LICENSE file located in the root directory of this source code.
//
// Source code: https://github.com/PrePoMax/PrePoMax

using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace PrePoMax.CadMode
{
    // A button over the 3D view. It never takes the keyboard, which stays with the view or the value being typed
    class CadModeButton : Button
    {
        // Variables
        private readonly Action<Graphics, Pen> _drawIcon;
        private bool _hovered;
        private bool _checked;


        // Properties
        public bool Checked { get { return _checked; } set { if (_checked != value) { _checked = value; Invalidate(); } } }
        public bool Dark { get; set; }
        public bool Outlined { get; set; }


        // Constructors
        public CadModeButton(string text, Action<Graphics, Pen> drawIcon, Size size)
        {
            SetStyle(ControlStyles.Selectable, false);
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            Text = text;
            AccessibleName = text;
            Size = size;
            Margin = Padding.Empty;
            TabStop = false;
            _drawIcon = drawIcon;
        }


        // Methods
        protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hovered = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            Color back = Color.White, fore = Color.FromArgb(27, 27, 27);
            if (_checked) { back = Color.FromArgb(15, 108, 189); fore = Color.White; }
            else if (Dark) { back = _hovered ? Color.FromArgb(70, 70, 70) : Color.FromArgb(27, 27, 27); fore = Color.White; }
            else if (_hovered && Enabled) back = Color.FromArgb(226, 238, 250);
            if (!Enabled) fore = Color.FromArgb(170, 170, 170);
            //
            Graphics g = e.Graphics;
            g.Clear(back);
            if (Outlined && !_checked)
                using (Pen border = new Pen(Color.FromArgb(150, 158, 165))) g.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
            Rectangle textArea = ClientRectangle;
            if (_drawIcon != null)
            {
                float scale = Height * 0.44f / 24;
                GraphicsState state = g.Save();
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TranslateTransform((Width - 24 * scale) / 2, Height * 0.1f);
                g.ScaleTransform(scale, scale);
                using (Pen pen = new Pen(fore, 1.8f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
                    _drawIcon(g, pen);
                g.Restore(state);
                textArea = new Rectangle(0, (int)(Height * 0.56), Width, (int)(Height * 0.42));
            }
            TextRenderer.DrawText(g, Text, Font, textArea, fore,
                                  TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }
    }

    // A line of the list of changes: done, the one the part is at, or taken back
    class CadModeStepButton : Button
    {
        // Variables
        private bool _hovered;


        // Properties
        public bool IsCurrent { get; set; }
        public bool IsUndone { get; set; }


        // Constructors
        public CadModeStepButton(string text, Size size)
        {
            SetStyle(ControlStyles.Selectable, false);
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            Text = text;
            AccessibleName = text;
            Size = size;
            Margin = Padding.Empty;
            TabStop = false;
        }


        // Methods
        protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hovered = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            Color fore = IsUndone ? Color.FromArgb(160, 160, 160) : Color.FromArgb(27, 27, 27);
            e.Graphics.Clear(IsCurrent ? Color.FromArgb(207, 228, 250) : _hovered ? Color.FromArgb(232, 241, 251) : Color.White);
            if (IsCurrent)
                using (Brush brush = new SolidBrush(Color.FromArgb(15, 108, 189))) e.Graphics.FillRectangle(brush, 0, 0, Height / 8, Height);
            TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(Height / 3, 0, Width - Height / 3, Height), fore,
                                  TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }

    // A white panel with a thin border that lays its controls out in a row
    class CadModePanel : FlowLayoutPanel
    {
        public CadModePanel()
        {
            DoubleBuffered = true;
            BackColor = Color.White;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            WrapContents = false;
            Visible = false;
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (Pen pen = new Pen(Color.FromArgb(176, 182, 187))) e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }
    }

    // A field for a number. The value is read as it is typed; null while it is not a number
    class CadModeField : TextBox
    {
        // Variables
        private bool _setting;


        // Events
        public event Action ValueTyped;


        // Properties
        public double? Value
        {
            get
            {
                double value;
                if (double.TryParse(Text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
                    !double.IsNaN(value) && !double.IsInfinity(value)) return value;
                return null;
            }
        }


        // Constructors
        public CadModeField(int width)
        {
            Width = width;
            TextAlign = HorizontalAlignment.Right;
            BorderStyle = BorderStyle.FixedSingle;
        }


        // Methods
        public void SetValue(double value)
        {
            string text = Math.Round(value, 4).ToString("0.####", CultureInfo.InvariantCulture);
            if (text == "-0") text = "0";
            if (Text == text) return;
            _setting = true;
            Text = text;
            if (Focused) SelectAll();
            _setting = false;
        }
        public void Activate()
        {
            Focus();
            SelectAll();
        }
        protected override void OnTextChanged(EventArgs e)
        {
            base.OnTextChanged(e);
            if (!_setting) ValueTyped?.Invoke();
        }
    }

    // The icons, drawn on a square of 24
    static class CadModeIcons
    {
        public static void Draw(CadModeTool tool, Graphics g, Pen p)
        {
            if (tool == CadModeTool.Select) g.DrawPolygon(p, Points(6, 3, 18, 12, 12, 13, 9, 19));
            else if (tool == CadModeTool.Pull)
            {
                g.DrawLine(p, 4, 20, 20, 20);
                g.DrawLine(p, 12, 16, 12, 4);
                g.DrawLines(p, Points(8, 8, 12, 4, 16, 8));
            }
            else if (tool == CadModeTool.Move)
            {
                g.DrawLine(p, 12, 3, 12, 21);
                g.DrawLine(p, 3, 12, 21, 12);
                g.DrawLines(p, Points(9, 6, 12, 3, 15, 6));
                g.DrawLines(p, Points(9, 18, 12, 21, 15, 18));
                g.DrawLines(p, Points(6, 9, 3, 12, 6, 15));
                g.DrawLines(p, Points(18, 9, 21, 12, 18, 15));
            }
            else if (tool == CadModeTool.Fill)
            {
                g.DrawRectangle(p, 4, 5, 16, 14);
                g.DrawEllipse(p, 9, 9, 6, 6);
                g.DrawLine(p, 4, 19, 20, 5);
            }
            else if (tool == CadModeTool.Fillet)
            {
                g.DrawLine(p, 4, 20, 4, 13);
                g.DrawArc(p, 4, 4, 18, 18, 180, 90);
                g.DrawLine(p, 13, 4, 20, 4);
            }
            else if (tool == CadModeTool.Chamfer) g.DrawLines(p, Points(4, 20, 4, 13, 13, 4, 20, 4));
            else if (tool == CadModeTool.Box)
            {
                g.DrawPolygon(p, Points(4, 8, 12, 4, 20, 8, 20, 16, 12, 20, 4, 16));
                g.DrawLines(p, Points(4, 8, 12, 12, 20, 8));
                g.DrawLine(p, 12, 12, 12, 20);
            }
            else if (tool == CadModeTool.Cylinder)
            {
                g.DrawEllipse(p, 5, 3, 14, 6);
                g.DrawLine(p, 5, 6, 5, 18);
                g.DrawLine(p, 19, 6, 19, 18);
                g.DrawArc(p, 5, 15, 14, 6, 0, 180);
            }
            else DrawMore(tool, g, p);
        }
        private static void DrawMore(CadModeTool tool, Graphics g, Pen p)
        {
            switch (tool)
            {
                case CadModeTool.Offset:
                    g.DrawPolygon(p, Points(3, 18, 9, 12, 21, 12, 15, 18));
                    g.DrawPolygon(p, Points(3, 10, 9, 4, 21, 4, 15, 10));
                    break;
                case CadModeTool.MovePart:
                    g.DrawLines(p, Points(9, 3, 9, 15, 21, 15));
                    g.DrawLine(p, 9, 15, 3, 21);
                    g.DrawLines(p, Points(6, 6, 9, 3, 12, 6));
                    g.DrawLines(p, Points(18, 12, 21, 15, 18, 18));
                    g.DrawArc(p, 7, 5, 12, 12, 290, 70);
                    break;
                case CadModeTool.Align:
                    g.DrawLine(p, 12, 2, 12, 22);
                    g.DrawRectangle(p, 3, 7, 9, 10);
                    g.DrawRectangle(p, 12, 4, 8, 7);
                    break;
                case CadModeTool.Mirror:
                    g.DrawLine(p, 12, 2, 12, 6);
                    g.DrawLine(p, 12, 10, 12, 14);
                    g.DrawLine(p, 12, 18, 12, 22);
                    g.DrawPolygon(p, Points(9, 6, 9, 18, 2, 18));
                    g.DrawPolygon(p, Points(15, 6, 15, 18, 22, 18));
                    break;
                case CadModeTool.Scale:
                    g.DrawRectangle(p, 3, 13, 8, 8);
                    g.DrawLines(p, Points(3, 9, 3, 3, 21, 3, 21, 21, 15, 21));
                    g.DrawLine(p, 11, 13, 17, 7);
                    g.DrawLines(p, Points(12, 7, 17, 7, 17, 12));
                    break;
                case CadModeTool.Split:
                    g.DrawPolygon(p, Points(3, 5, 9, 5, 9, 19, 3, 19));
                    g.DrawPolygon(p, Points(15, 5, 21, 5, 21, 19, 15, 19));
                    g.DrawLine(p, 12, 2, 12, 22);
                    break;
                case CadModeTool.Join:
                    g.DrawLines(p, Points(3, 9, 14, 9, 14, 3, 21, 3, 21, 14, 14, 14, 14, 20, 3, 20, 3, 9));
                    break;
                case CadModeTool.Compound:
                    g.DrawRectangle(p, 3, 9, 11, 11);
                    g.DrawRectangle(p, 14, 3, 7, 11);
                    break;
                case CadModeTool.Hide:
                case CadModeTool.ShowAll:
                    g.DrawArc(p, 2, 6, 20, 16, 200, 140);
                    g.DrawArc(p, 2, 2, 20, 16, 20, 140);
                    g.DrawEllipse(p, 9, 9, 6, 6);
                    if (tool == CadModeTool.Hide) g.DrawLine(p, 4, 21, 20, 3);
                    break;
                case CadModeTool.Delete:
                    g.DrawLine(p, 4, 6, 20, 6);
                    g.DrawLines(p, Points(6, 6, 7, 21, 17, 21, 18, 6));
                    g.DrawLines(p, Points(9, 6, 9, 3, 15, 3, 15, 6));
                    break;
                case CadModeTool.Clean:
                    g.DrawEllipse(p, 3, 3, 13, 13);
                    g.DrawLine(p, 14, 14, 21, 21);
                    g.DrawEllipse(p, 7, 7, 5, 5);
                    break;
                case CadModeTool.Midsurface:
                    g.DrawRectangle(p, 3, 6, 18, 12);
                    using (Pen dash = new Pen(p.Color, 2.4f) { DashStyle = DashStyle.Dash }) g.DrawLine(dash, 1, 12, 23, 12);
                    break;
                case CadModeTool.Repair:
                    g.DrawLine(p, 5, 19, 14, 10);
                    g.DrawArc(p, 11, 3, 10, 10, 330, 270);
                    break;
                case CadModeTool.SplitFace:
                    g.DrawPolygon(p, Points(2, 18, 8, 6, 22, 6, 16, 18));
                    g.DrawLine(p, 15, 6, 9, 18);
                    break;
                case CadModeTool.MergeFaces:
                    g.DrawPolygon(p, Points(2, 18, 8, 6, 22, 6, 16, 18));
                    g.DrawLine(p, 8, 12, 11, 12);
                    g.DrawLine(p, 13, 12, 16, 12);
                    break;
                case CadModeTool.DeleteFaces:
                    g.DrawPolygon(p, Points(2, 18, 8, 6, 22, 6, 16, 18));
                    g.DrawLine(p, 9, 9, 15, 15);
                    g.DrawLine(p, 15, 9, 9, 15);
                    break;
                case CadModeTool.FlipFace:
                    g.DrawLine(p, 3, 12, 21, 12);
                    g.DrawLine(p, 8, 10, 8, 3);
                    g.DrawLines(p, Points(5, 6, 8, 3, 11, 6));
                    g.DrawLine(p, 16, 14, 16, 21);
                    g.DrawLines(p, Points(13, 18, 16, 21, 19, 18));
                    break;
                case CadModeTool.ToShell:
                    g.DrawRectangle(p, 3, 4, 18, 16);
                    g.DrawRectangle(p, 7, 8, 10, 8);
                    break;
                case CadModeTool.ToSolid:
                    g.DrawRectangle(p, 3, 4, 18, 16);
                    for (int i = 0; i < 3; i++) g.DrawLine(p, 3, 10 + 5 * i, 9 + 5 * i, 4);
                    break;
                case CadModeTool.Check:
                    g.DrawLines(p, Points(4, 13, 9, 18, 20, 5));
                    break;
            }
        }
        public static void DrawUndo(Graphics g, Pen p)
        {
            g.DrawLines(p, Points(8, 5, 4, 9, 8, 13));
            g.DrawLine(p, 4, 9, 14, 9);
            g.DrawArc(p, 8, 9, 12, 11, 270, 180);
            g.DrawLine(p, 14, 20, 11, 20);
        }
        private static PointF[] Points(params float[] c)
        {
            return Enumerable.Range(0, c.Length / 2).Select(i => new PointF(c[2 * i], c[2 * i + 1])).ToArray();
        }
    }
}
