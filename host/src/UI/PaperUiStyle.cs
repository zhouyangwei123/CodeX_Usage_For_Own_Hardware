using System;
using System.Drawing;
using System.Windows.Forms;

namespace CodexToolsHost.UI
{
    internal static class PaperUiStyle
    {
        internal static readonly Color Surface = Color.FromArgb(255, 255, 253);
        internal static readonly Color Page = Color.FromArgb(247, 247, 243);
        internal static readonly Color Rail = Color.FromArgb(239, 239, 233);
        internal static readonly Color Ink = Color.FromArgb(33, 34, 31);
        internal static readonly Color Muted = Color.FromArgb(86, 87, 81);
        internal static readonly Color Rule = Color.FromArgb(198, 199, 192);
        internal static readonly Color Hover = Color.FromArgb(229, 230, 223);
        internal static readonly Font BodyFont = new Font("Microsoft YaHei UI", 10f);
        internal static readonly Font HeadingFont = new Font("Microsoft YaHei UI", 19f, FontStyle.Bold);
        internal static readonly Font SectionFont = new Font("Microsoft YaHei UI", 12f, FontStyle.Bold);
        internal static readonly Font MetricFont = new Font("Microsoft YaHei UI", 20f, FontStyle.Bold);
        private static readonly Color Pressed = Color.FromArgb(63, 65, 59);

        internal static Label Heading(string title)
        {
            return new Label { Text = title, Font = HeadingFont, AutoSize = true, Margin = new Padding(0, 0, 0, 12) };
        }

        internal static void FitAction(Button button)
        {
            button.AutoSize = true;
            button.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            button.Padding = new Padding(9, 4, 9, 4);
        }

        internal static void WrapLabel(Label label, Control content)
        {
            label.AutoSize = true;
            EventHandler fit = delegate
            {
                label.MaximumSize = new Size(Math.Max(1, content.ClientSize.Width -
                    content.Padding.Horizontal - label.Margin.Horizontal - 4), 0);
            };
            content.ClientSizeChanged += fit;
            fit(content, EventArgs.Empty);
        }

        internal static void StyleButton(Button button, bool primary = false)
        {
            button.UseVisualStyleBackColor = false;
            button.FlatStyle = FlatStyle.Flat;
            EventHandler update = delegate
            {
                bool strong = primary && button.Enabled;
                button.BackColor = strong ? Ink : (button.Enabled ? Surface : Rail);
                button.ForeColor = strong ? Color.White : (button.Enabled ? Ink : Muted);
                button.FlatAppearance.BorderColor = strong ? Ink : Rule;
                button.FlatAppearance.MouseOverBackColor = strong ? Pressed : Hover;
                button.FlatAppearance.MouseDownBackColor = strong ? Pressed : Rail;
            };
            button.EnabledChanged += update;
            update(button, EventArgs.Empty);
        }

        internal static void StyleContent(Control control, Button primary = null)
        {
            var page = control as TabPage;
            if (page != null)
            {
                page.UseVisualStyleBackColor = false;
                page.BackColor = Page;
                page.ForeColor = Ink;
            }
            var tabs = control as TabControl;
            if (tabs != null)
            {
                tabs.Padding = new Point(14, 6);
                tabs.Appearance = TabAppearance.FlatButtons;
                tabs.DrawMode = TabDrawMode.OwnerDrawFixed;
                tabs.DrawItem += DrawTab;
            }
            var button = control as Button;
            if (button != null) StyleButton(button, button == primary);
            var combo = control as ComboBox;
            if (combo != null)
            {
                combo.FlatStyle = FlatStyle.Flat;
                combo.BackColor = Surface;
                combo.ForeColor = Ink;
            }
            var text = control as TextBoxBase;
            if (text != null)
            {
                text.BorderStyle = BorderStyle.FixedSingle;
                text.BackColor = text.ReadOnly ? Page : Surface;
                text.ForeColor = Ink;
            }

            foreach (Control child in control.Controls) StyleContent(child, primary);
        }

        private static void DrawTab(object sender, DrawItemEventArgs e)
        {
            var tabs = (TabControl)sender;
            if (e.Index < 0 || e.Index >= tabs.TabPages.Count) return;
            bool selected = e.Index == tabs.SelectedIndex;
            using (var fill = new SolidBrush(selected ? Ink : Rail))
            using (var border = new Pen(selected ? Ink : Rule))
            {
                e.Graphics.FillRectangle(fill, e.Bounds);
                e.Graphics.DrawRectangle(border, e.Bounds.X, e.Bounds.Y, e.Bounds.Width - 1, e.Bounds.Height - 1);
            }
            TextRenderer.DrawText(e.Graphics, tabs.TabPages[e.Index].Text, tabs.Font, e.Bounds,
                selected ? Color.White : Ink, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            e.DrawFocusRectangle();
        }

        internal static void StyleMenu(ToolStripDropDownMenu menu)
        {
            StyleMenu(menu, new PaperMenuRenderer());
        }

        private static void StyleMenu(ToolStripDropDownMenu menu, ToolStripRenderer renderer)
        {
            menu.Renderer = renderer;
            menu.ShowCheckMargin = true;
            menu.ShowImageMargin = false;
            foreach (ToolStripItem item in menu.Items)
            {
                var group = item as ToolStripMenuItem;
                if (group != null && group.HasDropDownItems)
                    StyleMenu((ToolStripDropDownMenu)group.DropDown, renderer);
            }
        }

        private sealed class PaperMenuRenderer : ToolStripProfessionalRenderer
        {
            internal PaperMenuRenderer() : base(new PaperMenuColors())
            {
                RoundedEdges = false;
            }

            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                e.TextColor = e.Item.Enabled ? Ink : Muted;
                base.OnRenderItemText(e);
            }

            protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
            {
                e.ArrowColor = e.Item.Enabled ? Ink : Muted;
                base.OnRenderArrow(e);
            }

            protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
            {
                Rectangle box = e.ImageRectangle;
                int x = box.Left + box.Width / 2;
                int y = box.Top + box.Height / 2;
                int arm = Math.Max(3, box.Width / 4);
                using (var stroke = new Pen(e.Item.Enabled ? Ink : Muted, 1.5f))
                {
                    e.Graphics.DrawLines(stroke, new[] {
                        new Point(x - arm, y), new Point(x - 1, y + arm - 1), new Point(x + arm, y - arm)
                    });
                }
            }
        }

        private sealed class PaperMenuColors : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground { get { return Surface; } }
            public override Color ImageMarginGradientBegin { get { return Surface; } }
            public override Color ImageMarginGradientMiddle { get { return Surface; } }
            public override Color ImageMarginGradientEnd { get { return Surface; } }
            public override Color MenuBorder { get { return Rule; } }
            public override Color MenuItemSelected { get { return Hover; } }
            public override Color MenuItemBorder { get { return Hover; } }
            public override Color SeparatorDark { get { return Rule; } }
            public override Color SeparatorLight { get { return Surface; } }
            public override Color CheckBackground { get { return Rail; } }
            public override Color CheckSelectedBackground { get { return Rail; } }
            public override Color CheckPressedBackground { get { return Rail; } }
        }
    }
}
