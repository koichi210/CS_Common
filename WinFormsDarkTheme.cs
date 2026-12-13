// WinFormsツール共通のダークモード(WPF版は Wpf/WpfDarkTheme.cs)。
//
// ■使い方
//   1. 起動時(最初のフォームを作る前)に  WinFormsDarkTheme.Install("アプリ名");
//   2. フォームを作ったら  WinFormsDarkTheme.Attach(form);   … 表示したときに今のオン・オフで色を塗る
//      開いているフォームは SetDark のときにまとめて塗り直すので、Attach は作るたびに1回でよい
//   3. 右クリックメニューなどは  WinFormsDarkTheme.AttachMenu(menu);   … 開くたびに今のオン・オフで塗る
//   4. オン・オフの切り替えは  WinFormsDarkTheme.SetDark(true/false);   (設定画面のチェックボックスやメニューから)
//
// ■仕組み
// ダークにするとき、各コントロールの元の色(とボタンの FlatStyle)を覚えてから暗い色に塗り、ライトに戻すときに元へ戻す。
// 自前で描くコントロールは IWinFormsDarkThemeAware を実装すると、塗り替えのたびに呼ばれる。
// ラベルなどの文字色を後から変えるときは WinFormsDarkTheme.Adjust(色) を通すと、ダークのときは読める明るさの同系色になる。
// オン・オフは WPF 版と同じ HKCU\Software\StandardTemplate\DarkMode にアプリ名ごとに覚える。
#if NETCOREAPP
// null 許容を有効にしたプロジェクト(秘書さんなど)でも警告が出ないように
#nullable disable
#endif
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace StandardTemplate
{
    // 自前で描くコントロール用。ダークとライトが切り替わるたびに呼ばれる(子コントロールはこの後に通常どおり塗る)
    public interface IWinFormsDarkThemeAware
    {
        void ApplyDarkTheme(Boolean dark);
    }

    public static class WinFormsDarkTheme
    {
        public const String RegistryKeyPath = @"Software\StandardTemplate\DarkMode";

        public static readonly Color WindowColor = Color.FromArgb(0x20, 0x20, 0x20);
        public static readonly Color TextColor = Color.FromArgb(0xE6, 0xE6, 0xE6);
        public static readonly Color TextDimColor = Color.FromArgb(0x8C, 0x8C, 0x8C);
        public static readonly Color InputColor = Color.FromArgb(0x2A, 0x2A, 0x2A);
        public static readonly Color ControlColor = Color.FromArgb(0x33, 0x33, 0x33);
        public static readonly Color ControlHoverColor = Color.FromArgb(0x3E, 0x3E, 0x3E);
        public static readonly Color ControlPressedColor = Color.FromArgb(0x4D, 0x4D, 0x4D);
        public static readonly Color BorderColor = Color.FromArgb(0x5C, 0x5C, 0x5C);
        public static readonly Color MenuColor = Color.FromArgb(0x2B, 0x2B, 0x2B);
        public static readonly Color MenuHoverColor = Color.FromArgb(0x3F, 0x4A, 0x57);

        private sealed class SavedColors
        {
            public Color BackColor;
            public Color ForeColor;
            public FlatStyle FlatStyle;
            public Color FlatBorderColor;
            public Color FlatMouseOverBackColor;
            public Color FlatMouseDownBackColor;
            public Boolean UseVisualStyleBackColor;
        }

        private static readonly ConditionalWeakTable<Control, SavedColors> _saved = new ConditionalWeakTable<Control, SavedColors>();
        private static String _appName;

        public static Boolean IsDark { get; private set; }

        // オン・オフが変わったとき(フォームとメニューの塗り直しの後)
        public static event EventHandler Changed;

        public static void Install(String appName)
        {
            _appName = appName;
            IsDark = ReadSetting(appName);
            SetNativeMenuTheme(IsDark);
        }

        public static void SetDark(Boolean dark)
        {
            if (_appName == null || dark == IsDark)
            {
                return;
            }
            WriteSetting(_appName, dark);
            IsDark = dark;
            SetNativeMenuTheme(dark);
            foreach (Form form in Application.OpenForms.Cast<Form>().ToList())
            {
                Apply(form);
            }
            EventHandler handler = Changed;
            if (handler != null)
            {
                handler(null, EventArgs.Empty);
            }
        }

        public static void Attach(Form form)
        {
            form.HandleCreated += (s, e) => ApplyTitleBar(form, false);
            form.Load += (s, e) => Apply(form);
            if (form.IsHandleCreated)
            {
                Apply(form);
            }
        }

        // ContextMenuStrip など。開くたびに(サブメニューも)今のオン・オフで塗る
        public static void AttachMenu(ToolStripDropDown menu)
        {
            menu.Opening += (s, e) => ApplyMenu(menu);
            ApplyMenu(menu);
        }

        public static void ApplyMenu(ToolStrip strip)
        {
            if (IsDark)
            {
                if (!(strip.Renderer is DarkMenuRenderer))
                {
                    strip.Renderer = new DarkMenuRenderer();
                }
            }
            else if (strip.Renderer is DarkMenuRenderer)
            {
                strip.RenderMode = ToolStripRenderMode.ManagerRenderMode;
            }
            foreach (ToolStripItem item in strip.Items)
            {
                ToolStripDropDownItem dropDownItem = item as ToolStripDropDownItem;
                if (dropDownItem != null && dropDownItem.HasDropDownItems)
                {
                    ApplyMenu(dropDownItem.DropDown);
                }
            }
        }

        // 文字色をダークのときに読める色へ寄せる(ライトのときはそのまま返す)
        public static Color Adjust(Color lightColor)
        {
            if (!IsDark || lightColor.IsEmpty || lightColor.A == 0)
            {
                return lightColor;
            }
            Single brightness = lightColor.GetBrightness();
            Single saturation = lightColor.GetSaturation();
            if (saturation < 0.15f)
            {
                // 黒・灰色: 暗いほど明るく(黒は普通の文字色、灰色は控えめな灰色)
                return brightness < 0.25f ? TextColor : brightness < 0.75f ? Color.FromArgb(0xA8, 0xA8, 0xA8) : lightColor;
            }
            if (brightness >= 0.6f)
            {
                return lightColor;
            }
            // 赤・緑などの濃い色: 色合いはそのままで明るくする
            return FromHsl(lightColor.GetHue(), Math.Min(1f, saturation), 0.72f);
        }

        public static void Apply(Control root)
        {
            Boolean dark = IsDark;
            ApplyControl(root, dark);
            Form form = root as Form;
            if (form != null)
            {
                ApplyTitleBar(form, true);
                if (form.MainMenuStrip != null)
                {
                    ApplyMenu(form.MainMenuStrip);
                }
            }
            root.Invalidate(true);
        }

        private static void ApplyControl(Control control, Boolean dark)
        {
            IWinFormsDarkThemeAware aware = control as IWinFormsDarkThemeAware;
            if (aware != null)
            {
                aware.ApplyDarkTheme(dark);
            }
            else if (dark)
            {
                Darken(control);
            }
            else
            {
                Restore(control);
            }
            ToolStrip strip = control as ToolStrip;
            if (strip != null)
            {
                ApplyMenu(strip);
            }
            foreach (Control child in control.Controls)
            {
                ApplyControl(child, dark);
            }
        }

        private static void Darken(Control control)
        {
            SavedColors saved;
            if (!_saved.TryGetValue(control, out saved))
            {
                saved = new SavedColors { BackColor = control.BackColor, ForeColor = control.ForeColor };
                ButtonBase buttonBase = control as ButtonBase;
                if (buttonBase != null)
                {
                    saved.FlatStyle = buttonBase.FlatStyle;
                    saved.FlatBorderColor = buttonBase.FlatAppearance.BorderColor;
                    saved.FlatMouseOverBackColor = buttonBase.FlatAppearance.MouseOverBackColor;
                    saved.FlatMouseDownBackColor = buttonBase.FlatAppearance.MouseDownBackColor;
                    saved.UseVisualStyleBackColor = buttonBase.UseVisualStyleBackColor;
                }
                _saved.Add(control, saved);
            }

            if (control is Button)
            {
                Button button = (Button)control;
                button.FlatStyle = FlatStyle.Flat;
                button.FlatAppearance.BorderColor = BorderColor;
                button.FlatAppearance.MouseOverBackColor = ControlHoverColor;
                button.FlatAppearance.MouseDownBackColor = ControlPressedColor;
                button.BackColor = ControlColor;
                button.ForeColor = TextColor;
            }
            else if (control is TextBoxBase || control is ListBox || control is ComboBox || control is ListView
                || control is TreeView || control is UpDownBase)
            {
                control.BackColor = InputColor;
                control.ForeColor = TextColor;
                SetControlTheme(control, control is ComboBox ? "DarkMode_CFD" : "DarkMode_Explorer");
            }
            else
            {
                // フォーム・パネル・ラベル・チェックボックスなど。文字色は元の色を明るく寄せる
                control.BackColor = saved.BackColor.A == 0 ? saved.BackColor : WindowColor;
                control.ForeColor = Adjust(saved.ForeColor);
            }
        }

        private static void Restore(Control control)
        {
            SavedColors saved;
            if (!_saved.TryGetValue(control, out saved))
            {
                return;
            }
            control.BackColor = saved.BackColor;
            control.ForeColor = saved.ForeColor;
            ButtonBase buttonBase = control as ButtonBase;
            if (buttonBase != null)
            {
                buttonBase.FlatStyle = saved.FlatStyle;
                buttonBase.FlatAppearance.BorderColor = saved.FlatBorderColor;
                buttonBase.FlatAppearance.MouseOverBackColor = saved.FlatMouseOverBackColor;
                buttonBase.FlatAppearance.MouseDownBackColor = saved.FlatMouseDownBackColor;
                buttonBase.UseVisualStyleBackColor = saved.UseVisualStyleBackColor;
            }
            if (control is TextBoxBase || control is ListBox || control is ComboBox || control is ListView
                || control is TreeView || control is UpDownBase)
            {
                SetControlTheme(control, null);
            }
            _saved.Remove(control);
        }

        // 自前で描くコントロールのスクロールバーを暗く(戻す)する(IWinFormsDarkThemeAware の中から呼ぶ用)
        public static void ApplyScrollBars(Control control, Boolean dark)
        {
            SetControlTheme(control, dark ? "DarkMode_Explorer" : null);
        }

        private static void SetControlTheme(Control control, String themeName)
        {
            if (!control.IsHandleCreated)
            {
                return;
            }
            try
            {
                SetWindowTheme(control.Handle, themeName, null);
            }
            catch (Exception)
            {
                // テーマの無い環境ではスクロールバーなどが明るいまま
            }
        }

        public static Boolean ReadSetting(String appName)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RegistryKeyPath))
                {
                    Object value = key == null ? null : key.GetValue(appName);
                    return value is Int32 && (Int32)value != 0;
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static void WriteSetting(String appName, Boolean dark)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RegistryKeyPath))
                {
                    key.SetValue(appName, dark ? 1 : 0, RegistryValueKind.DWord);
                }
            }
            catch (Exception)
            {
                // 覚えられなくても、今の画面の切り替えはできているのでそのまま
            }
        }

        private static void ApplyTitleBar(Form form, Boolean redraw)
        {
            if (!form.IsHandleCreated)
            {
                return;
            }
            try
            {
                Int32 value = IsDark ? 1 : 0;
                // 20 は Windows 10 20H1 以降、19 はそれより前の番号
                if (DwmSetWindowAttribute(form.Handle, 20, ref value, sizeof(Int32)) != 0)
                {
                    DwmSetWindowAttribute(form.Handle, 19, ref value, sizeof(Int32));
                }
                if (redraw)
                {
                    SetWindowPos(form.Handle, IntPtr.Zero, 0, 0, 0, 0, 0x1 | 0x2 | 0x4 | 0x10 | 0x20);   // NOSIZE|NOMOVE|NOZORDER|NOACTIVATE|FRAMECHANGED
                }
            }
            catch (Exception)
            {
                // DWM の無い環境ではタイトルバーは明るいまま
            }
        }

        // システムメニュー・エディットの右クリックメニューなど、ネイティブのメニューを暗くする(Windows 10 1903 以降)
        private static void SetNativeMenuTheme(Boolean dark)
        {
            try
            {
                SetPreferredAppMode(dark ? 2 : 0);   // 2 = ForceDark, 0 = Default
                FlushMenuThemes();
            }
            catch (Exception)
            {
                // 古いWindowsでは序数が無い・意味が違うので何もしない
            }
        }

        private static Color FromHsl(Single hue, Single saturation, Single lightness)
        {
            Single c = (1 - Math.Abs(2 * lightness - 1)) * saturation;
            Single x = c * (1 - Math.Abs(hue / 60f % 2 - 1));
            Single m = lightness - c / 2;
            Single r, g, b;
            if (hue < 60) { r = c; g = x; b = 0; }
            else if (hue < 120) { r = x; g = c; b = 0; }
            else if (hue < 180) { r = 0; g = c; b = x; }
            else if (hue < 240) { r = 0; g = x; b = c; }
            else if (hue < 300) { r = x; g = 0; b = c; }
            else { r = c; g = 0; b = x; }
            return Color.FromArgb((Int32)Math.Round((r + m) * 255), (Int32)Math.Round((g + m) * 255), (Int32)Math.Round((b + m) * 255));
        }

        // 右クリックメニュー用の暗い描き方
        private sealed class DarkMenuRenderer : ToolStripProfessionalRenderer
        {
            public DarkMenuRenderer() : base(new DarkColorTable())
            {
                RoundedEdges = false;
            }

            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                e.TextColor = e.Item.Enabled ? TextColor : TextDimColor;
                base.OnRenderItemText(e);
            }

            protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
            {
                e.ArrowColor = e.Item == null || e.Item.Enabled ? TextColor : TextDimColor;
                base.OnRenderArrow(e);
            }

            protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
            {
                // 標準のチェックの絵は黒いので、明るい線で描き直す
                Rectangle r = e.ImageRectangle;
                using (SolidBrush back = new SolidBrush(MenuHoverColor))
                {
                    e.Graphics.FillRectangle(back, r);
                }
                using (Pen pen = new Pen(e.Item.Enabled ? TextColor : TextDimColor, Math.Max(1.5f, r.Height / 9f)))
                {
                    System.Drawing.Drawing2D.SmoothingMode oldMode = e.Graphics.SmoothingMode;
                    e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    e.Graphics.DrawLines(pen, new[]
                    {
                        new PointF(r.Left + r.Width * 0.22f, r.Top + r.Height * 0.52f),
                        new PointF(r.Left + r.Width * 0.42f, r.Top + r.Height * 0.72f),
                        new PointF(r.Left + r.Width * 0.78f, r.Top + r.Height * 0.30f),
                    });
                    e.Graphics.SmoothingMode = oldMode;
                }
            }
        }

        private sealed class DarkColorTable : ProfessionalColorTable
        {
            public DarkColorTable()
            {
                UseSystemColors = false;
            }

            public override Color ToolStripDropDownBackground { get { return MenuColor; } }
            public override Color ImageMarginGradientBegin { get { return MenuColor; } }
            public override Color ImageMarginGradientMiddle { get { return MenuColor; } }
            public override Color ImageMarginGradientEnd { get { return MenuColor; } }
            public override Color MenuBorder { get { return BorderColor; } }
            public override Color MenuItemBorder { get { return MenuHoverColor; } }
            public override Color MenuItemSelected { get { return MenuHoverColor; } }
            public override Color MenuItemSelectedGradientBegin { get { return MenuHoverColor; } }
            public override Color MenuItemSelectedGradientEnd { get { return MenuHoverColor; } }
            public override Color MenuItemPressedGradientBegin { get { return MenuHoverColor; } }
            public override Color MenuItemPressedGradientMiddle { get { return MenuHoverColor; } }
            public override Color MenuItemPressedGradientEnd { get { return MenuHoverColor; } }
            public override Color MenuStripGradientBegin { get { return MenuColor; } }
            public override Color MenuStripGradientEnd { get { return MenuColor; } }
            public override Color ToolStripGradientBegin { get { return MenuColor; } }
            public override Color ToolStripGradientMiddle { get { return MenuColor; } }
            public override Color ToolStripGradientEnd { get { return MenuColor; } }
            public override Color ToolStripBorder { get { return BorderColor; } }
            public override Color SeparatorDark { get { return BorderColor; } }
            public override Color SeparatorLight { get { return MenuColor; } }
            public override Color CheckBackground { get { return MenuHoverColor; } }
            public override Color CheckSelectedBackground { get { return MenuHoverColor; } }
            public override Color CheckPressedBackground { get { return MenuHoverColor; } }
            public override Color ButtonSelectedHighlight { get { return MenuHoverColor; } }
            public override Color ButtonSelectedBorder { get { return MenuHoverColor; } }
        }

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        private static extern Int32 SetWindowTheme(IntPtr hWnd, String pszSubAppName, String pszSubIdList);

        [DllImport("dwmapi.dll")]
        private static extern Int32 DwmSetWindowAttribute(IntPtr hwnd, Int32 attr, ref Int32 attrValue, Int32 attrSize);

        [DllImport("user32.dll")]
        private static extern Boolean SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, Int32 x, Int32 y, Int32 cx, Int32 cy, UInt32 uFlags);

        [DllImport("uxtheme.dll", EntryPoint = "#135")]
        private static extern Int32 SetPreferredAppMode(Int32 appMode);

        [DllImport("uxtheme.dll", EntryPoint = "#136")]
        private static extern void FlushMenuThemes();
    }
}
