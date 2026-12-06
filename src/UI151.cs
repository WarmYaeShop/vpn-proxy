using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
namespace EpicUA {
    sealed class WarningViewport : Panel {
        int offset;
        int contentHeight;
        bool arranging;
        public WarningViewport() { DoubleBuffered = true; AutoScroll = false; TabStop = true; }
        public void ResetScroll() { offset = 0; }
        public void SetContentHeight(int height) { contentHeight = height; ArrangeRows(); }
        void ArrangeRows() {
            if (arranging) return;
            arranging = true;
            offset = Math.Max(0, Math.Min(offset, Math.Max(0, contentHeight - ClientSize.Height)));
            int y = -offset;
            foreach (Control row in Controls) {
                row.Top = y;
                y += row.Height + (int)Math.Round(8 * DeviceScale());
            }
            arranging = false;
            Invalidate();
        }
        float DeviceScale() { using (var g = CreateGraphics()) return g.DpiY / 96f; }
        protected override void OnMouseWheel(MouseEventArgs e) {
            offset -= Math.Sign(e.Delta) * 38;
            ArrangeRows();
            base.OnMouseWheel(e);
        }
        protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); ArrangeRows(); }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); Focus(); }
        protected override void OnMouseDown(MouseEventArgs e) {
            base.OnMouseDown(e);
            if (e.X < ClientSize.Width - 12 || contentHeight <= ClientSize.Height) return;
            offset = (int)((double)e.Y / Math.Max(1,ClientSize.Height) * contentHeight) - ClientSize.Height / 2;
            ArrangeRows();
        }
        protected override void OnPaint(PaintEventArgs e) {
            base.OnPaint(e);
            if (contentHeight <= ClientSize.Height || ClientSize.Height <= 0) return;
            int height = Math.Max(14, ClientSize.Height * ClientSize.Height / contentHeight);
            int top = offset * (ClientSize.Height - height) / Math.Max(1, contentHeight - ClientSize.Height);
            using (var brush = new SolidBrush(Theme.Muted)) e.Graphics.FillRectangle(brush, ClientSize.Width - 7, top, 4, height);
        }
    }
}
