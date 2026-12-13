// WPFツール共通のダークモード。
//
// ■使い方
//   1. App.OnStartup で、最初の窓を作る前に  WpfDarkTheme.Install("アプリ名");
//      (窓のXAMLが BasedOn="{StaticResource {x:Type Button}}" でここのスタイルを参照するため、窓より先に入れる)
//   2. メイン窓のコンストラクタで  WpfDarkTheme.AttachSystemMenu(this);
//      タイトルバー左上のメニュー(システムメニュー)に「ダークモード」を足す。WpfDataFolderMenu.Attach より後に呼ぶと
//      「データ保存先を変更」のすぐ下に並ぶ。設定画面を持つツールは、そこのチェックボックスから SetDark を呼べばよい。
//
// ■仕組み
// ライトのときは今までの見た目のまま(Windows標準のテーマ)。各コントロールの暗黙スタイルは DataTrigger だけを持ち、
// ダークのときだけ色とテンプレートを差し替える。ダークのときは SystemColors のキーも暗い色で上書きするので、
// 窓の背景・Label・DataGridの編集中のTextBoxなど、標準テーマが SystemColors を参照している所も暗くなる。
// タイトルバーは DWM、システムメニューなどのネイティブのメニューは uxtheme(非公開の序数)で暗くする。
//
// ■ダークにならない所(窓のXAML側で気をつける)
// ・色の直書き(Background="White" 等)は暗黙スタイルより強いので、そのまま残る。
//   {x:Static stc:WpfDarkTheme.State} の IsDark を DataTrigger で見て色を切り替える。
// ・窓の Resources に BasedOn なしの暗黙スタイルや、HeaderStyle・RowStyle など明示のスタイルを置くと、ここのスタイルが
//   使われない。BasedOn="{StaticResource {x:Type DataGridColumnHeader}}" のように書く。
// ・MessageBox・ファイル選択などのWindows標準ダイアログは明るいまま。
// ・行のハイライトなど、薄い色を直書きしたい所は {DynamicResource StcTheme.HighlightBackground}(薄い黄色)・
//   StcTheme.ErrorBackground(薄いピンク)・StcTheme.ActiveBackground(薄い緑)を使うと、ダークのときは暗い同系色になる。
//
// オン・オフは HKCU\Software\StandardTemplate\DarkMode にアプリ名ごとに覚える(PCごとの見た目の好みなので、
// データ保存先のJSONとは別にしている)。
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using Microsoft.Win32;

namespace StandardTemplate.Wpf
{
    // DataTrigger から {x:Static stc:WpfDarkTheme.State} の IsDark を見るための入れ物
    public sealed class WpfDarkThemeState : INotifyPropertyChanged
    {
        private Boolean _isDark;

        public Boolean IsDark
        {
            get { return _isDark; }
            internal set
            {
                if (_isDark == value)
                {
                    return;
                }
                _isDark = value;
                PropertyChangedEventHandler handler = PropertyChanged;
                if (handler != null)
                {
                    handler(this, new PropertyChangedEventArgs("IsDark"));
                }
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;
    }

    public static class WpfDarkTheme
    {
        public const String RegistryKeyPath = @"Software\StandardTemplate\DarkMode";

        private static readonly WpfDarkThemeState _state = new WpfDarkThemeState();
        private static String _appName;
        private static ResourceDictionary _styles;
        private static ResourceDictionary _darkColors;

        public static WpfDarkThemeState State
        {
            get { return _state; }
        }

        public static Boolean IsDark
        {
            get { return _state.IsDark; }
        }

        // オン・オフが変わったとき(Install直後の最初の適用では呼ばない)
        public static event EventHandler Changed;

        public static void Install(String appName)
        {
            if (_styles != null || Application.Current == null)
            {
                return;
            }
            _appName = appName;
            _styles = LoadStyles();
            AddDerivedTypeStyles(_styles);
            _darkColors = CreateDarkSystemColors();
            Application.Current.Resources.MergedDictionaries.Add(_styles);

            // 子ウィンドウ(ダイアログ)のタイトルバーも揃える
            EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
                new RoutedEventHandler((s, e) => ApplyTitleBar(s as Window, false)));

            Apply(ReadSetting(appName));
        }

        public static void SetDark(Boolean dark)
        {
            if (_styles == null || dark == IsDark)
            {
                return;
            }
            WriteSetting(_appName, dark);
            Apply(dark);
            foreach (Window window in Application.Current.Windows)
            {
                ApplyTitleBar(window, true);
            }
            EventHandler handler = Changed;
            if (handler != null)
            {
                handler(null, EventArgs.Empty);
            }
        }

        // タイトルバー左上のメニューに「ダークモード」を足す(チェック付きで、選ぶたびにオン・オフが切り替わる)
        public static void AttachSystemMenu(Window targetWindow)
        {
            targetWindow.SourceInitialized += (s, e) =>
            {
                IntPtr hWnd = new WindowInteropHelper(targetWindow).Handle;
                ApplyTitleBar(targetWindow, false);
                IntPtr systemMenu = GetSystemMenu(hWnd, false);
                Int32 count = GetMenuItemCount(systemMenu);
                // 標準の項目(最後が「閉じる」)のすぐ後なら区切り線を入れる。WpfDataFolderMenu が先に足していれば続けて並べる
                if (count > 0 && GetMenuItemID(systemMenu, count - 1) == SC_CLOSE)
                {
                    AppendMenu(systemMenu, MF_SEPARATOR, UIntPtr.Zero, String.Empty);
                }
                AppendMenu(systemMenu, MF_STRING | (IsDark ? MF_CHECKED : 0), (UIntPtr)SysMenuIdDarkMode, "ダークモード(&N)");
                Changed += (sender, args) =>
                    CheckMenuItem(systemMenu, SysMenuIdDarkMode, MF_BYCOMMAND | (IsDark ? MF_CHECKED : MF_UNCHECKED));

                HwndSource.FromHwnd(hWnd).AddHook((IntPtr hwnd, Int32 msg, IntPtr wParam, IntPtr lParam, ref Boolean handled) =>
                {
                    if (msg == WM_SYSCOMMAND && (wParam.ToInt64() & 0xFFF0) == SysMenuIdDarkMode)
                    {
                        handled = true;
                        SetDark(!IsDark);
                    }
                    return IntPtr.Zero;
                });
            };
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

        private static void Apply(Boolean dark)
        {
            _state.IsDark = dark;
            IList<ResourceDictionary> merged = Application.Current.Resources.MergedDictionaries;
            if (dark && !merged.Contains(_darkColors))
            {
                merged.Add(_darkColors);
            }
            else if (!dark)
            {
                merged.Remove(_darkColors);
            }
            SetNativeMenuTheme(dark);
        }

        private static void ApplyTitleBar(Window window, Boolean redraw)
        {
            if (window == null)
            {
                return;
            }
            IntPtr hWnd = new WindowInteropHelper(window).Handle;
            if (hWnd == IntPtr.Zero)
            {
                return;
            }
            try
            {
                Int32 value = IsDark ? 1 : 0;
                // 20 は Windows 10 20H1 以降、19 はそれより前の番号
                if (DwmSetWindowAttribute(hWnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref value, sizeof(Int32)) != 0)
                {
                    DwmSetWindowAttribute(hWnd, DWMWA_USE_IMMERSIVE_DARK_MODE_OLD, ref value, sizeof(Int32));
                }
                if (redraw)
                {
                    SetWindowPos(hWnd, IntPtr.Zero, 0, 0, 0, 0,
                        SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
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

        private static ResourceDictionary LoadStyles()
        {
            String assemblyName = typeof(WpfDarkTheme).Assembly.GetName().Name;
            String xaml = StylesXaml
                .Replace("{DARK}", "{Binding IsDark, Source={x:Static local:WpfDarkTheme.State}}")
                .Replace("ASSEMBLY_NAME", assemblyName);
            return (ResourceDictionary)XamlReader.Parse(xaml);
        }

        // TextBoxEx・ListBoxEx など、派生クラスにも同じスタイルを効かせる(暗黙スタイルは型ぴったりにしか効かないため)
        private static void AddDerivedTypeStyles(ResourceDictionary styles)
        {
            List<Assembly> assemblies = new List<Assembly>();
            Assembly entry = Assembly.GetEntryAssembly();
            if (entry != null)
            {
                assemblies.Add(entry);
            }
            if (!assemblies.Contains(typeof(WpfDarkTheme).Assembly))
            {
                assemblies.Add(typeof(WpfDarkTheme).Assembly);
            }
            foreach (Assembly assembly in assemblies)
            {
                Type[] types;
                try
                {
                    types = assembly.GetTypes();
                }
                catch (ReflectionTypeLoadException ex)
                {
                    types = ex.Types;
                }
                foreach (Type type in types)
                {
                    if (type == null || type.IsAbstract || styles.Contains(type) || !typeof(FrameworkElement).IsAssignableFrom(type))
                    {
                        continue;
                    }
                    for (Type baseType = type.BaseType; baseType != null; baseType = baseType.BaseType)
                    {
                        Style baseStyle = styles.Contains(baseType) ? styles[baseType] as Style : null;
                        if (baseStyle != null)
                        {
                            styles[type] = new Style(type, baseStyle);
                            break;
                        }
                    }
                }
            }
        }

        private static ResourceDictionary CreateDarkSystemColors()
        {
            ResourceDictionary colors = new ResourceDictionary();
            AddSystemColor(colors, SystemColors.WindowBrushKey, SystemColors.WindowColorKey, WindowColor);
            AddSystemColor(colors, SystemColors.WindowTextBrushKey, SystemColors.WindowTextColorKey, TextColor);
            AddSystemColor(colors, SystemColors.ControlBrushKey, SystemColors.ControlColorKey, ControlColor);
            AddSystemColor(colors, SystemColors.ControlTextBrushKey, SystemColors.ControlTextColorKey, TextColor);
            AddSystemColor(colors, SystemColors.ControlLightBrushKey, SystemColors.ControlLightColorKey, Color.FromRgb(0x3A, 0x3A, 0x3A));
            AddSystemColor(colors, SystemColors.ControlLightLightBrushKey, SystemColors.ControlLightLightColorKey, Color.FromRgb(0x44, 0x44, 0x44));
            AddSystemColor(colors, SystemColors.ControlDarkBrushKey, SystemColors.ControlDarkColorKey, Color.FromRgb(0x5C, 0x5C, 0x5C));
            AddSystemColor(colors, SystemColors.ControlDarkDarkBrushKey, SystemColors.ControlDarkDarkColorKey, Color.FromRgb(0x18, 0x18, 0x18));
            AddSystemColor(colors, SystemColors.GrayTextBrushKey, SystemColors.GrayTextColorKey, Color.FromRgb(0x8C, 0x8C, 0x8C));
            AddSystemColor(colors, SystemColors.MenuBrushKey, SystemColors.MenuColorKey, MenuColor);
            AddSystemColor(colors, SystemColors.MenuBarBrushKey, SystemColors.MenuBarColorKey, MenuColor);
            AddSystemColor(colors, SystemColors.MenuTextBrushKey, SystemColors.MenuTextColorKey, TextColor);
            AddSystemColor(colors, SystemColors.InfoBrushKey, SystemColors.InfoColorKey, ControlColor);
            AddSystemColor(colors, SystemColors.InfoTextBrushKey, SystemColors.InfoTextColorKey, TextColor);
            AddSystemColor(colors, SystemColors.HotTrackBrushKey, SystemColors.HotTrackColorKey, Color.FromRgb(0x6C, 0xB6, 0xFF));
            // DigitalClock の背景(ライトは薄い水色)
            AddSystemColor(colors, SystemColors.GradientActiveCaptionBrushKey, SystemColors.GradientActiveCaptionColorKey, Color.FromRgb(0x2A, 0x36, 0x44));
            // 選択中の行がフォーカスを失ったときの色(.NET 4.5 で増えたキーなので、4.0 向けのツールでもビルドできるよう名前で探す)
            AddSystemBrushByName(colors, "InactiveSelectionHighlightBrushKey", Color.FromRgb(0x3A, 0x3D, 0x41));
            AddSystemBrushByName(colors, "InactiveSelectionHighlightTextBrushKey", TextColor);
            // ツール側で使う色(ライトの値は StylesXaml の同じキー)
            colors["StcTheme.HighlightBackground"] = FrozenBrush(Color.FromRgb(0x4D, 0x45, 0x1E));   // 実行中の行など(ライトは薄い黄色)
            colors["StcTheme.ErrorBackground"] = FrozenBrush(Color.FromRgb(0x4A, 0x26, 0x26));       // 問題のある値(ライトは薄いピンク)
            colors["StcTheme.ActiveBackground"] = FrozenBrush(Color.FromRgb(0x1E, 0x40, 0x32));      // 今の対象のまとまり(ライトは薄い緑)
            return colors;
        }

        private static void AddSystemColor(ResourceDictionary colors, ResourceKey brushKey, ResourceKey colorKey, Color color)
        {
            colors[brushKey] = FrozenBrush(color);
            colors[colorKey] = color;
        }

        private static void AddSystemBrushByName(ResourceDictionary colors, String propertyName, Color color)
        {
            PropertyInfo property = typeof(SystemColors).GetProperty(propertyName, BindingFlags.Public | BindingFlags.Static);
            ResourceKey brushKey = property == null ? null : property.GetValue(null, null) as ResourceKey;
            if (brushKey != null)
            {
                colors[brushKey] = FrozenBrush(color);
            }
        }

        private static SolidColorBrush FrozenBrush(Color color)
        {
            SolidColorBrush brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        private static readonly Color WindowColor = Color.FromRgb(0x20, 0x20, 0x20);
        private static readonly Color TextColor = Color.FromRgb(0xE6, 0xE6, 0xE6);
        private static readonly Color ControlColor = Color.FromRgb(0x2D, 0x2D, 0x2D);
        private static readonly Color MenuColor = Color.FromRgb(0x2B, 0x2B, 0x2B);

        // 属性値は ' で囲む(C# の逐語的文字列に入れるため)。{DARK} は LoadStyles で DataTrigger のバインディングに置き換える
        private const String StylesXaml = @"
<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
                    xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
                    xmlns:local='clr-namespace:StandardTemplate.Wpf;assembly=ASSEMBLY_NAME'>
  <SolidColorBrush x:Key='StcDark.Window' Color='#202020' />
  <SolidColorBrush x:Key='StcDark.Text' Color='#E6E6E6' />
  <SolidColorBrush x:Key='StcDark.TextDim' Color='#8C8C8C' />
  <SolidColorBrush x:Key='StcDark.Control' Color='#333333' />
  <SolidColorBrush x:Key='StcDark.ControlHover' Color='#3E3E3E' />
  <SolidColorBrush x:Key='StcDark.ControlPressed' Color='#4D4D4D' />
  <SolidColorBrush x:Key='StcDark.Checked' Color='#33506E' />
  <SolidColorBrush x:Key='StcDark.Input' Color='#2A2A2A' />
  <SolidColorBrush x:Key='StcDark.Border' Color='#5C5C5C' />
  <SolidColorBrush x:Key='StcDark.BorderHover' Color='#8A8A8A' />
  <SolidColorBrush x:Key='StcDark.Accent' Color='#4A90E2' />
  <SolidColorBrush x:Key='StcDark.Menu' Color='#2B2B2B' />
  <SolidColorBrush x:Key='StcDark.MenuHover' Color='#3F4A57' />
  <SolidColorBrush x:Key='StcDark.Header' Color='#2D2D2D' />
  <SolidColorBrush x:Key='StcDark.GridLine' Color='#3D3D3D' />
  <SolidColorBrush x:Key='StcDark.Glyph' Color='#E6E6E6' />
  <SolidColorBrush x:Key='StcDark.Thumb' Color='#5A5A5A' />
  <SolidColorBrush x:Key='StcDark.ThumbHover' Color='#7A7A7A' />
  <SolidColorBrush x:Key='StcDark.ThumbPressed' Color='#959595' />
  <SolidColorBrush x:Key='StcDark.DisabledBg' Color='#262626' />
  <SolidColorBrush x:Key='StcDark.DisabledBorder' Color='#3F3F3F' />
  <SolidColorBrush x:Key='StcDark.Link' Color='#6CB6FF' />

  <!-- ツール側が {DynamicResource StcTheme.〜} で使う色。ダークのときは CreateDarkSystemColors の同じキーが上書きする -->
  <SolidColorBrush x:Key='StcTheme.HighlightBackground' Color='LightYellow' />
  <SolidColorBrush x:Key='StcTheme.ErrorBackground' Color='MistyRose' />
  <SolidColorBrush x:Key='StcTheme.ActiveBackground' Color='#CDFFE6' />

  <!-- ===== ボタン ===== -->
  <ControlTemplate x:Key='StcDark.ButtonTemplate' TargetType='{x:Type Button}'>
    <Border x:Name='bd' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}'
            BorderThickness='{TemplateBinding BorderThickness}' SnapsToDevicePixels='True'>
      <ContentPresenter x:Name='cp' Focusable='False' Margin='{TemplateBinding Padding}' RecognizesAccessKey='True'
                        HorizontalAlignment='{TemplateBinding HorizontalContentAlignment}'
                        VerticalAlignment='{TemplateBinding VerticalContentAlignment}'
                        SnapsToDevicePixels='{TemplateBinding SnapsToDevicePixels}' />
    </Border>
    <ControlTemplate.Triggers>
      <Trigger Property='IsDefaulted' Value='True'>
        <Setter TargetName='bd' Property='BorderBrush' Value='{StaticResource StcDark.Accent}' />
      </Trigger>
      <Trigger Property='IsMouseOver' Value='True'>
        <Setter TargetName='bd' Property='Background' Value='{StaticResource StcDark.ControlHover}' />
        <Setter TargetName='bd' Property='BorderBrush' Value='{StaticResource StcDark.BorderHover}' />
      </Trigger>
      <Trigger Property='IsPressed' Value='True'>
        <Setter TargetName='bd' Property='Background' Value='{StaticResource StcDark.ControlPressed}' />
        <Setter TargetName='bd' Property='BorderBrush' Value='{StaticResource StcDark.Accent}' />
      </Trigger>
      <Trigger Property='IsEnabled' Value='False'>
        <Setter TargetName='bd' Property='Background' Value='{StaticResource StcDark.DisabledBg}' />
        <Setter TargetName='bd' Property='BorderBrush' Value='{StaticResource StcDark.DisabledBorder}' />
        <Setter TargetName='cp' Property='TextElement.Foreground' Value='{StaticResource StcDark.TextDim}' />
      </Trigger>
    </ControlTemplate.Triggers>
  </ControlTemplate>

  <ControlTemplate x:Key='StcDark.ToggleButtonTemplate' TargetType='{x:Type ToggleButton}'>
    <Border x:Name='bd' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}'
            BorderThickness='{TemplateBinding BorderThickness}' SnapsToDevicePixels='True'>
      <ContentPresenter x:Name='cp' Focusable='False' Margin='{TemplateBinding Padding}' RecognizesAccessKey='True'
                        HorizontalAlignment='{TemplateBinding HorizontalContentAlignment}'
                        VerticalAlignment='{TemplateBinding VerticalContentAlignment}'
                        SnapsToDevicePixels='{TemplateBinding SnapsToDevicePixels}' />
    </Border>
    <ControlTemplate.Triggers>
      <Trigger Property='IsChecked' Value='True'>
        <Setter TargetName='bd' Property='Background' Value='{StaticResource StcDark.Checked}' />
        <Setter TargetName='bd' Property='BorderBrush' Value='{StaticResource StcDark.Accent}' />
      </Trigger>
      <Trigger Property='IsMouseOver' Value='True'>
        <Setter TargetName='bd' Property='Background' Value='{StaticResource StcDark.ControlHover}' />
        <Setter TargetName='bd' Property='BorderBrush' Value='{StaticResource StcDark.BorderHover}' />
      </Trigger>
      <Trigger Property='IsPressed' Value='True'>
        <Setter TargetName='bd' Property='Background' Value='{StaticResource StcDark.ControlPressed}' />
        <Setter TargetName='bd' Property='BorderBrush' Value='{StaticResource StcDark.Accent}' />
      </Trigger>
      <Trigger Property='IsEnabled' Value='False'>
        <Setter TargetName='bd' Property='Background' Value='{StaticResource StcDark.DisabledBg}' />
        <Setter TargetName='bd' Property='BorderBrush' Value='{StaticResource StcDark.DisabledBorder}' />
        <Setter TargetName='cp' Property='TextElement.Foreground' Value='{StaticResource StcDark.TextDim}' />
      </Trigger>
    </ControlTemplate.Triggers>
  </ControlTemplate>

  <ControlTemplate x:Key='StcDark.RepeatButtonTemplate' TargetType='{x:Type RepeatButton}'>
    <Border x:Name='bd' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}'
            BorderThickness='{TemplateBinding BorderThickness}' SnapsToDevicePixels='True'>
      <ContentPresenter x:Name='cp' Focusable='False' Margin='{TemplateBinding Padding}' RecognizesAccessKey='True'
                        HorizontalAlignment='{TemplateBinding HorizontalContentAlignment}'
                        VerticalAlignment='{TemplateBinding VerticalContentAlignment}' />
    </Border>
    <ControlTemplate.Triggers>
      <Trigger Property='IsMouseOver' Value='True'>
        <Setter TargetName='bd' Property='Background' Value='{StaticResource StcDark.ControlHover}' />
        <Setter TargetName='bd' Property='BorderBrush' Value='{StaticResource StcDark.BorderHover}' />
      </Trigger>
      <Trigger Property='IsPressed' Value='True'>
        <Setter TargetName='bd' Property='Background' Value='{StaticResource StcDark.ControlPressed}' />
      </Trigger>
      <Trigger Property='IsEnabled' Value='False'>
        <Setter TargetName='bd' Property='Background' Value='{StaticResource StcDark.DisabledBg}' />
        <Setter TargetName='cp' Property='TextElement.Foreground' Value='{StaticResource StcDark.TextDim}' />
      </Trigger>
    </ControlTemplate.Triggers>
  </ControlTemplate>

  <Style TargetType='{x:Type Button}'>
    <Style.Triggers>
      <DataTrigger Binding='{DARK}' Value='True'>
        <Setter Property='Background' Value='{StaticResource StcDark.Control}' />
        <Setter Property='Foreground' Value='{StaticResource StcDark.Text}' />
        <Setter Property='BorderBrush' Value='{StaticResource StcDark.Border}' />
        <Setter Property='Template' Value='{StaticResource StcDark.ButtonTemplate}' />
      </DataTrigger>
    </Style.Triggers>
  </Style>

  <Style TargetType='{x:Type ToggleButton}'>
    <Style.Triggers>
      <DataTrigger Binding='{DARK}' Value='True'>
        <Setter Property='Background' Value='{StaticResource StcDark.Control}' />
        <Setter Property='Foreground' Value='{StaticResource StcDark.Text}' />
        <Setter Property='BorderBrush' Value='{StaticResource StcDark.Border}' />
        <Setter Property='Template' Value='{StaticResource StcDark.ToggleButtonTemplate}' />
      </DataTrigger>
    </Style.Triggers>
  </Style>

  <Style TargetType='{x:Type RepeatButton}'>
    <Style.Triggers>
      <DataTrigger Binding='{DARK}' Value='True'>
        <Setter Property='Background' Value='{StaticResource StcDark.Control}' />
        <Setter Property='Foreground' Value='{StaticResource StcDark.Text}' />
        <Setter Property='BorderBrush' Value='{StaticResource StcDark.Border}' />
        <Setter Property='Template' Value='{StaticResource StcDark.RepeatButtonTemplate}' />
      </DataTrigger>
    </Style.Triggers>
  </Style>

  <!-- ===== 入力欄(標準のテンプレートのまま色だけ変える) ===== -->
  <Style TargetType='{x:Type TextBox}'>
    <Style.Triggers>
      <DataTrigger Binding='{DARK}' Value='True'>
        <Setter Property='Background' Value='{StaticResource StcDark.Input}' />
        <Setter Property='Foreground' Value='{StaticResource StcDark.Text}' />
        <Setter Property='BorderBrush' Value='{StaticResource StcDark.Border}' />
        <Setter Property='CaretBrush' Value='{StaticResource StcDark.Text}' />
        <Setter Property='SelectionBrush' Value='{StaticResource StcDark.Accent}' />
      </DataTrigger>
    </Style.Triggers>
  </Style>

  <Style TargetType='{x:Type PasswordBox}'>
    <Style.Triggers>
      <DataTrigger Binding='{DARK}' Value='True'>
        <Setter Property='Background' Value='{StaticResource StcDark.Input}' />
        <Setter Property='Foreground' Value='{StaticResource StcDark.Text}' />
        <Setter Property='BorderBrush' Value='{StaticResource StcDark.Border}' />
        <Setter Property='CaretBrush' Value='{StaticResource StcDark.Text}' />
        <Setter Property='SelectionBrush' Value='{StaticResource StcDark.Accent}' />
      </DataTrigger>
    </Style.Triggers>
  </Style>

  <Style TargetType='{x:Type RichTextBox}'>
    <Style.Triggers>
      <DataTrigger Binding='{DARK}' Value='True'>
        <Setter Property='Background' Value='{StaticResource StcDark.Input}' />
        <Setter Property='Foreground' Value='{StaticResource StcDark.Text}' />
        <Setter Property='BorderBrush' Value='{StaticResource StcDark.Border}' />
        <Setter Property='CaretBrush' Value='{StaticResource StcDark.Text}' />
        <Setter Property='SelectionBrush' Value='{StaticResource StcDark.Accent}' />
      </DataTrigger>
    </Style.Triggers>
  </Style>

  <!-- ===== チェックボックス・ラジオボタン(標準と同じ寸法) ===== -->
  <ControlTemplate x:Key='StcDark.CheckBoxTemplate' TargetType='{x:Type CheckBox}'>
    <Grid x:Name='templateRoot' Background='Transparent' SnapsToDevicePixels='True'>
      <Grid.ColumnDefinitions>
        <ColumnDefinition Width='Auto' />
        <ColumnDefinition Width='*' />
      </Grid.ColumnDefinitions>
      <Border x:Name='box' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}'
              BorderThickness='{TemplateBinding BorderThickness}' Margin='1'
              HorizontalAlignment='{TemplateBinding HorizontalContentAlignment}'
              VerticalAlignment='{TemplateBinding VerticalContentAlignment}'>
        <Grid>
          <Path x:Name='mark' Margin='1' Opacity='0' Stretch='None' Fill='{StaticResource StcDark.Glyph}'
                Data='F1 M 9.97498,1.22334L 4.6983,9.09834L 4.52164,9.09834L 0,5.19331L 1.27664,3.52165L 4.255,6.08833L 8.33331,1.52588e-005L 9.97498,1.22334 Z' />
          <Rectangle x:Name='indeterminate' Margin='2' Opacity='0' Fill='{StaticResource StcDark.Glyph}' />
        </Grid>
      </Border>
      <ContentPresenter x:Name='cp' Grid.Column='1' Focusable='False' RecognizesAccessKey='True' Margin='{TemplateBinding Padding}'
                        HorizontalAlignment='{TemplateBinding HorizontalContentAlignment}'
                        VerticalAlignment='{TemplateBinding VerticalContentAlignment}'
                        SnapsToDevicePixels='{TemplateBinding SnapsToDevicePixels}' />
    </Grid>
    <ControlTemplate.Triggers>
      <Trigger Property='HasContent' Value='True'>
        <Setter Property='Padding' Value='4,-1,0,0' />
      </Trigger>
      <Trigger Property='IsMouseOver' Value='True'>
        <Setter TargetName='box' Property='BorderBrush' Value='{StaticResource StcDark.BorderHover}' />
        <Setter TargetName='box' Property='Background' Value='{StaticResource StcDark.ControlHover}' />
      </Trigger>
      <Trigger Property='IsPressed' Value='True'>
        <Setter TargetName='box' Property='Background' Value='{StaticResource StcDark.ControlPressed}' />
      </Trigger>
      <Trigger Property='IsChecked' Value='True'>
        <Setter TargetName='mark' Property='Opacity' Value='1' />
      </Trigger>
      <Trigger Property='IsChecked' Value='{x:Null}'>
        <Setter TargetName='indeterminate' Property='Opacity' Value='1' />
      </Trigger>
      <Trigger Property='IsEnabled' Value='False'>
        <Setter TargetName='box' Property='Background' Value='{StaticResource StcDark.DisabledBg}' />
        <Setter TargetName='box' Property='BorderBrush' Value='{StaticResource StcDark.DisabledBorder}' />
        <Setter TargetName='mark' Property='Fill' Value='{StaticResource StcDark.TextDim}' />
        <Setter TargetName='indeterminate' Property='Fill' Value='{StaticResource StcDark.TextDim}' />
        <Setter TargetName='cp' Property='TextElement.Foreground' Value='{StaticResource StcDark.TextDim}' />
      </Trigger>
    </ControlTemplate.Triggers>
  </ControlTemplate>

  <ControlTemplate x:Key='StcDark.RadioButtonTemplate' TargetType='{x:Type RadioButton}'>
    <Grid x:Name='templateRoot' Background='Transparent' SnapsToDevicePixels='True'>
      <Grid.ColumnDefinitions>
        <ColumnDefinition Width='Auto' />
        <ColumnDefinition Width='*' />
      </Grid.ColumnDefinitions>
      <Border x:Name='box' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}'
              BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='100' Margin='1,1,2,1'
              HorizontalAlignment='{TemplateBinding HorizontalContentAlignment}'
              VerticalAlignment='{TemplateBinding VerticalContentAlignment}'>
        <Grid Margin='2'>
          <Ellipse x:Name='mark' MinWidth='6' MinHeight='6' Opacity='0' Fill='{StaticResource StcDark.Glyph}' />
        </Grid>
      </Border>
      <ContentPresenter x:Name='cp' Grid.Column='1' Focusable='False' RecognizesAccessKey='True' Margin='{TemplateBinding Padding}'
                        HorizontalAlignment='{TemplateBinding HorizontalContentAlignment}'
                        VerticalAlignment='{TemplateBinding VerticalContentAlignment}'
                        SnapsToDevicePixels='{TemplateBinding SnapsToDevicePixels}' />
    </Grid>
    <ControlTemplate.Triggers>
      <Trigger Property='HasContent' Value='True'>
        <Setter Property='Padding' Value='4,-1,0,0' />
      </Trigger>
      <Trigger Property='IsMouseOver' Value='True'>
        <Setter TargetName='box' Property='BorderBrush' Value='{StaticResource StcDark.BorderHover}' />
        <Setter TargetName='box' Property='Background' Value='{StaticResource StcDark.ControlHover}' />
      </Trigger>
      <Trigger Property='IsPressed' Value='True'>
        <Setter TargetName='box' Property='Background' Value='{StaticResource StcDark.ControlPressed}' />
      </Trigger>
      <Trigger Property='IsChecked' Value='True'>
        <Setter TargetName='mark' Property='Opacity' Value='1' />
      </Trigger>
      <Trigger Property='IsEnabled' Value='False'>
        <Setter TargetName='box' Property='Background' Value='{StaticResource StcDark.DisabledBg}' />
        <Setter TargetName='box' Property='BorderBrush' Value='{StaticResource StcDark.DisabledBorder}' />
        <Setter TargetName='mark' Property='Fill' Value='{StaticResource StcDark.TextDim}' />
        <Setter TargetName='cp' Property='TextElement.Foreground' Value='{StaticResource StcDark.TextDim}' />
      </Trigger>
    </ControlTemplate.Triggers>
  </ControlTemplate>

  <Style TargetType='{x:Type CheckBox}'>
    <Style.Triggers>
      <DataTrigger Binding='{DARK}' Value='True'>
        <Setter Property='Background' Value='{StaticResource StcDark.Input}' />
        <Setter Property='Foreground' Value='{StaticResource StcDark.Text}' />
        <Setter Property='BorderBrush' Value='{StaticResource StcDark.Border}' />
        <Setter Property='Template' Value='{StaticResource StcDark.CheckBoxTemplate}' />
      </DataTrigger>
    </Style.Triggers>
  </Style>

  <Style TargetType='{x:Type RadioButton}'>
    <Style.Triggers>
      <DataTrigger Binding='{DARK}' Value='True'>
        <Setter Property='Background' Value='{StaticResource StcDark.Input}' />
        <Setter Property='Foreground' Value='{StaticResource StcDark.Text}' />
        <Setter Property='BorderBrush' Value='{StaticResource StcDark.Border}' />
        <Setter Property='Template' Value='{StaticResource StcDark.RadioButtonTemplate}' />
      </DataTrigger>
    </Style.Triggers>
  </Style>

  <!-- ===== コンボボックス ===== -->
  <ControlTemplate x:Key='StcDark.ComboToggleTemplate' TargetType='{x:Type ToggleButton}'>
    <Border x:Name='bd' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}'
            BorderThickness='{TemplateBinding BorderThickness}' SnapsToDevicePixels='True'>
      <Border x:Name='arrowArea' HorizontalAlignment='Right' Background='Transparent' SnapsToDevicePixels='True'
              Width='{DynamicResource {x:Static SystemParameters.VerticalScrollBarWidthKey}}'>
        <Path x:Name='arrow' HorizontalAlignment='Center' VerticalAlignment='Center' Fill='{StaticResource StcDark.Glyph}'
              Data='F1 M 0,0 L 2.667,2.66665 L 5.3334,0 L 5.3334,-1.78168 L 2.6667,0.88501 L0,-1.78168 L0,0 Z' />
      </Border>
    </Border>
    <ControlTemplate.Triggers>
      <Trigger Property='IsMouseOver' Value='True'>
        <Setter TargetName='bd' Property='BorderBrush' Value='{StaticResource StcDark.BorderHover}' />
        <Setter TargetName='arrowArea' Property='Background' Value='{StaticResource StcDark.ControlHover}' />
      </Trigger>
      <Trigger Property='IsChecked' Value='True'>
        <Setter TargetName='arrowArea' Property='Background' Value='{StaticResource StcDark.ControlPressed}' />
      </Trigger>
      <Trigger Property='IsEnabled' Value='False'>
        <Setter TargetName='bd' Property='Background' Value='{StaticResource StcDark.DisabledBg}' />
        <Setter TargetName='bd' Property='BorderBrush' Value='{StaticResource StcDark.DisabledBorder}' />
        <Setter TargetName='arrow' Property='Fill' Value='{StaticResource StcDark.TextDim}' />
      </Trigger>
    </ControlTemplate.Triggers>
  </ControlTemplate>

  <Style x:Key='StcDark.ComboEditableTextBox' TargetType='{x:Type TextBox}'>
    <Setter Property='OverridesDefaultStyle' Value='True' />
    <Setter Property='AllowDrop' Value='True' />
    <Setter Property='MinWidth' Value='0' />
    <Setter Property='MinHeight' Value='0' />
    <Setter Property='FocusVisualStyle' Value='{x:Null}' />
    <Setter Property='Foreground' Value='{StaticResource StcDark.Text}' />
    <Setter Property='CaretBrush' Value='{StaticResource StcDark.Text}' />
    <Setter Property='SelectionBrush' Value='{StaticResource StcDark.Accent}' />
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='{x:Type TextBox}'>
          <ScrollViewer x:Name='PART_ContentHost' Background='Transparent' Focusable='False'
                        HorizontalScrollBarVisibility='Hidden' VerticalScrollBarVisibility='Hidden' />
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <ControlTemplate x:Key='StcDark.ComboBoxTemplate' TargetType='{x:Type ComboBox}'>
    <Grid x:Name='templateRoot' SnapsToDevicePixels='True'>
      <Grid.ColumnDefinitions>
        <ColumnDefinition Width='*' />
        <ColumnDefinition Width='0' MinWidth='{DynamicResource {x:Static SystemParameters.VerticalScrollBarWidthKey}}' />
      </Grid.ColumnDefinitions>
      <Popup x:Name='PART_Popup' Grid.ColumnSpan='2' AllowsTransparency='True' Margin='1' Placement='Bottom'
             IsOpen='{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}'
             PopupAnimation='{DynamicResource {x:Static SystemParameters.ComboBoxPopupAnimationKey}}'>
        <Border x:Name='dropDownBorder' Background='{StaticResource StcDark.Menu}' BorderBrush='{StaticResource StcDark.Border}'
                BorderThickness='1' MaxHeight='{TemplateBinding MaxDropDownHeight}'
                MinWidth='{Binding ActualWidth, ElementName=templateRoot}'>
          <ScrollViewer x:Name='DropDownScrollViewer'>
            <ItemsPresenter x:Name='ItemsPresenter' KeyboardNavigation.DirectionalNavigation='Contained'
                            SnapsToDevicePixels='{TemplateBinding SnapsToDevicePixels}' />
          </ScrollViewer>
        </Border>
      </Popup>
      <ToggleButton x:Name='toggleButton' Grid.ColumnSpan='2' Focusable='False' ClickMode='Press'
                    Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}'
                    BorderThickness='{TemplateBinding BorderThickness}' Template='{StaticResource StcDark.ComboToggleTemplate}'
                    IsChecked='{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}' />
      <ContentPresenter x:Name='contentPresenter' IsHitTestVisible='False' Margin='{TemplateBinding Padding}'
                        Content='{TemplateBinding SelectionBoxItem}' ContentTemplate='{TemplateBinding SelectionBoxItemTemplate}'
                        ContentTemplateSelector='{TemplateBinding ItemTemplateSelector}'
                        ContentStringFormat='{TemplateBinding SelectionBoxItemStringFormat}'
                        HorizontalAlignment='{TemplateBinding HorizontalContentAlignment}'
                        VerticalAlignment='{TemplateBinding VerticalContentAlignment}'
                        SnapsToDevicePixels='{TemplateBinding SnapsToDevicePixels}' />
      <Border x:Name='editableBorder' Visibility='Collapsed' Margin='{TemplateBinding BorderThickness}'>
        <TextBox x:Name='PART_EditableTextBox' Margin='{TemplateBinding Padding}'
                 Style='{StaticResource StcDark.ComboEditableTextBox}'
                 IsReadOnly='{Binding IsReadOnly, RelativeSource={RelativeSource TemplatedParent}}'
                 HorizontalContentAlignment='{TemplateBinding HorizontalContentAlignment}'
                 VerticalContentAlignment='{TemplateBinding VerticalContentAlignment}' />
      </Border>
    </Grid>
    <ControlTemplate.Triggers>
      <Trigger Property='HasItems' Value='False'>
        <Setter TargetName='dropDownBorder' Property='Height' Value='95' />
      </Trigger>
      <Trigger Property='IsEditable' Value='True'>
        <Setter TargetName='toggleButton' Property='Background' Value='{StaticResource StcDark.Input}' />
        <Setter TargetName='contentPresenter' Property='Visibility' Value='Collapsed' />
        <Setter TargetName='editableBorder' Property='Visibility' Value='Visible' />
      </Trigger>
      <Trigger Property='IsEnabled' Value='False'>
        <Setter TargetName='contentPresenter' Property='TextElement.Foreground' Value='{StaticResource StcDark.TextDim}' />
        <Setter TargetName='PART_EditableTextBox' Property='Foreground' Value='{StaticResource StcDark.TextDim}' />
      </Trigger>
    </ControlTemplate.Triggers>
  </ControlTemplate>

  <Style TargetType='{x:Type ComboBox}'>
    <Style.Triggers>
      <DataTrigger Binding='{DARK}' Value='True'>
        <Setter Property='Background' Value='{StaticResource StcDark.Control}' />
        <Setter Property='Foreground' Value='{StaticResource StcDark.Text}' />
        <Setter Property='BorderBrush' Value='{StaticResource StcDark.Border}' />
        <Setter Property='Template' Value='{StaticResource StcDark.ComboBoxTemplate}' />
      </DataTrigger>
    </Style.Triggers>
  </Style>

  <Style TargetType='{x:Type ComboBoxItem}'>
    <Style.Triggers>
      <DataTrigger Binding='{DARK}' Value='True'>
        <Setter Property='Foreground' Value='{StaticResource StcDark.Text}' />
      </DataTrigger>
    </Style.Triggers>
  </Style>

  <!-- ===== 一覧(項目の選択色は標準の半透明の青のままで暗い背景でも読める) ===== -->
  <Style TargetType='{x:Type ListBox}'>
    <Style.Triggers>
      <DataTrigger Binding='{DARK}' Value='True'>
        <Setter Property='Background' Value='{StaticResource StcDark.Input}' />
        <Setter Property='Foreground' Value='{StaticResource StcDark.Text}' />
        <Setter Property='BorderBrush' Value='{StaticResource StcDark.Border}' />
      </DataTrigger>
    </Style.Triggers>
  </Style>

  <Style TargetType='{x:Type ListView}'>
    <Style.Triggers>
      <DataTrigger Binding='{DARK}' Value='True'>
        <Setter Property='Background' Value='{StaticResource StcDark.Input}' />
        <Setter Property='Foreground' Value='{StaticResource StcDark.Text}' />
        <Setter Property='BorderBrush' Value='{StaticResource StcDark.Border}' />
      </DataTrigger>
    </Style.Triggers>
  </Style>

  <Style TargetType='{x:Type TreeView}'>
    <Style.Triggers>
      <DataTrigger Binding='{DARK}' Value='True'>
        <Setter Property='Background' Value='{StaticResource StcDark.Input}' />
        <Setter Property='Foreground' Value='{StaticResource StcDark.Text}' />
        <Setter Property='BorderBrush' Value='{StaticResource StcDark.Border}' />
      </DataTrigger>
    </Style.Triggers>
  </Style>

  <Style x:Key='StcDark.HeaderGripper' TargetType='{x:Type Thumb}'>
    <Setter Property='Width' Value='8' />
    <Setter Property='Background' Value='Transparent' />
    <Setter Property='Cursor' Value='SizeWE' />
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='{x:Type Thumb}'>
          <Border Background='{TemplateBinding Background}' Padding='{TemplateBinding Padding}' />
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <ControlTemplate x:Key='StcDark.GridViewHeaderTemplate' TargetType='{x:Type GridViewColumnHeader}'>
    <Grid SnapsToDevicePixels='True'>
      <Border x:Name='bd' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}'
              BorderThickness='0,0,1,1' Padding='{TemplateBinding Padding}'>
        <ContentPresenter x:Name='cp' Margin='0,3,0,3' RecognizesAccessKey='True'
                          HorizontalAlignment='{TemplateBinding HorizontalContentAlignment}'
                          VerticalAlignment='{TemplateBinding VerticalContentAlignment}'
                          SnapsToDevicePixels='{TemplateBinding SnapsToDevicePixels}' />
      </Border>
      <Thumb x:Name='PART_HeaderGripper' HorizontalAlignment='Right' Margin='0,0,-4,0' Style='{StaticResource StcDark.HeaderGripper}' />
    </Grid>
    <ControlTemplate.Triggers>
      <Trigger Property='IsMouseOver' Value='True'>
        <Setter TargetName='bd' Property='Background' Value='{StaticResource StcDark.ControlHover}' />
      </Trigger>
      <Trigger Property='IsPressed' Value='True'>
        <Setter TargetName='bd' Property='Background' Value='{StaticResource StcDark.ControlPressed}' />
      </Trigger>
      <Trigger Property='Role' Value='Padding'>
        <Setter TargetName='PART_HeaderGripper' Property='Visibility' Value='Collapsed' />
        <Setter TargetName='bd' Property='BorderThickness' Value='0,0,0,1' />
      </Trigger>
      <Trigger Property='Role' Value='Floating'>
        <Setter Property='Opacity' Value='0.7' />
        <Setter TargetName='PART_HeaderGripper' Property='Visibility' Value='Collapsed' />
      </Trigger>
    </ControlTemplate.Triggers>
  </ControlTemplate>

  <Style TargetType='{x:Type GridViewColumnHeader}'>
    <Style.Triggers>
      <DataTrigger Binding='{DARK}' Value='True'>
        <Setter Property='Background' Value='{StaticResource StcDark.Header}' />
        <Setter Property='Foreground' Value='{StaticResource StcDark.Text}' />
        <Setter Property='BorderBrush' Value='{StaticResource StcDark.GridLine}' />
        <Setter Property='Template' Value='{StaticResource StcDark.GridViewHeaderTemplate}' />
      </DataTrigger>
    </Style.Triggers>
  </Style>

  <!-- ===== DataGrid ===== -->
  <ControlTemplate x:Key='StcDark.DataGridHeaderTemplate' TargetType='{x:Type DataGridColumnHeader}'>
    <Grid SnapsToDevicePixels='True'>
      <Border x:Name='bd' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}'
              BorderThickness='{TemplateBinding BorderThickness}' Padding='{TemplateBinding Padding}'>
        <ContentPresenter RecognizesAccessKey='True'
                          HorizontalAlignment='{TemplateBinding HorizontalContentAlignment}'
                          VerticalAlignment='{TemplateBinding VerticalContentAlignment}'
                          SnapsToDevicePixels='{TemplateBinding SnapsToDevicePixels}' />
      </Border>
      <Path x:Name='sortArrow' HorizontalAlignment='Center' VerticalAlignment='Top' Margin='0,1,0,0' Width='7' Height='4'
            Stretch='Fill' Visibility='Collapsed' Fill='{StaticResource StcDark.TextDim}' Data='M 0,4 L 3.5,0 L 7,4 Z' />
      <Thumb x:Name='PART_LeftHeaderGripper' HorizontalAlignment='Left' Style='{StaticResource StcDark.HeaderGripper}' />
      <Thumb x:Name='PART_RightHeaderGripper' HorizontalAlignment='Right' Style='{StaticResource StcDark.HeaderGripper}' />
    </Grid>
    <ControlTemplate.Triggers>
      <Trigger Property='IsMouseOver' Value='True'>
        <Setter TargetName='bd' Property='Background' Value='{StaticResource StcDark.ControlHover}' />
      </Trigger>
      <Trigger Property='IsPressed' Value='True'>
        <Setter TargetName='bd' Property='Background' Value='{StaticResource StcDark.ControlPressed}' />
      </Trigger>
      <Trigger Property='SortDirection' Value='Ascending'>
        <Setter TargetName='sortArrow' Property='Visibility' Value='Visible' />
      </Trigger>
      <Trigger Property='SortDirection' Value='Descending'>
        <Setter TargetName='sortArrow' Property='Visibility' Value='Visible' />
        <Setter TargetName='sortArrow' Property='Data' Value='M 0,0 L 7,0 L 3.5,4 Z' />
      </Trigger>
    </ControlTemplate.Triggers>
  </ControlTemplate>

  <Style TargetType='{x:Type DataGridColumnHeader}'>
    <Style.Triggers>
      <DataTrigger Binding='{DARK}' Value='True'>
        <Setter Property='Background' Value='{StaticResource StcDark.Header}' />
        <Setter Property='Foreground' Value='{StaticResource StcDark.Text}' />
        <Setter Property='BorderBrush' Value='{StaticResource StcDark.GridLine}' />
        <Setter Property='BorderThickness' Value='0,0,1,1' />
        <Setter Property='Padding' Value='5,4,4,3' />
        <Setter Property='Template' Value='{StaticResource StcDark.DataGridHeaderTemplate}' />
      </DataTrigger>
    </Style.Triggers>
  </Style>

  <!-- 行見出し: 標準と同じく文字のまわりに3の余白(行の高さも標準と同じになる)。枠で高さが増えないよう、線は右だけ -->
  <Style x:Key='StcDark.RowHeaderGripper' TargetType='{x:Type Thumb}'>
    <Setter Property='Height' Value='8' />
    <Setter Property='Background' Value='Transparent' />
    <Setter Property='Cursor' Value='SizeNS' />
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='{x:Type Thumb}'>
          <Border Background='{TemplateBinding Background}' Padding='{TemplateBinding Padding}' />
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <ControlTemplate x:Key='StcDark.DataGridRowHeaderTemplate' TargetType='{x:Type DataGridRowHeader}'>
    <Grid SnapsToDevicePixels='True'>
      <Border Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='0,0,1,0'>
        <ContentPresenter Margin='3' HorizontalAlignment='Left' VerticalAlignment='Top' RecognizesAccessKey='True'
                          SnapsToDevicePixels='{TemplateBinding SnapsToDevicePixels}' />
      </Border>
      <Thumb x:Name='PART_TopHeaderGripper' VerticalAlignment='Top' Style='{StaticResource StcDark.RowHeaderGripper}' />
      <Thumb x:Name='PART_BottomHeaderGripper' VerticalAlignment='Bottom' Style='{StaticResource StcDark.RowHeaderGripper}' />
    </Grid>
  </ControlTemplate>

  <Style TargetType='{x:Type DataGridRowHeader}'>
    <Style.Triggers>
      <DataTrigger Binding='{DARK}' Value='True'>
        <Setter Property='Background' Value='{StaticResource StcDark.Header}' />
        <Setter Property='Foreground' Value='{StaticResource StcDark.Text}' />
        <Setter Property='BorderBrush' Value='{StaticResource StcDark.GridLine}' />
        <Setter Property='Template' Value='{StaticResource StcDark.DataGridRowHeaderTemplate}' />
      </DataTrigger>
    </Style.Triggers>
  </Style>

  <Style TargetType='{x:Type DataGrid}'>
    <Style.Triggers>
      <DataTrigger Binding='{DARK}' Value='True'>
        <Setter Property='Background' Value='{StaticResource StcDark.Input}' />
        <Setter Property='Foreground' Value='{StaticResource StcDark.Text}' />
        <Setter Property='BorderBrush' Value='{StaticResource StcDark.Border}' />
        <Setter Property='RowBackground' Value='{StaticResource StcDark.Input}' />
        <Setter Property='HorizontalGridLinesBrush' Value='{StaticResource StcDark.GridLine}' />
        <Setter Property='VerticalGridLinesBrush' Value='{StaticResource StcDark.GridLine}' />
      </DataTrigger>
    </Style.Triggers>
  </Style>

  <!-- ===== タブ ===== -->
  <ControlTemplate x:Key='StcDark.TabItemTemplate' TargetType='{x:Type TabItem}'>
    <Grid x:Name='templateRoot' SnapsToDevicePixels='True'>
      <Border x:Name='bd' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}'
              BorderThickness='1,1,1,0' Margin='0' />
      <ContentPresenter x:Name='cp' ContentSource='Header' Focusable='False' RecognizesAccessKey='True' Margin='{TemplateBinding Padding}'
                        HorizontalAlignment='{Binding HorizontalContentAlignment, RelativeSource={RelativeSource AncestorType={x:Type ItemsControl}}}'
                        VerticalAlignment='{Binding VerticalContentAlignment, RelativeSource={RelativeSource AncestorType={x:Type ItemsControl}}}'
                        SnapsToDevicePixels='{TemplateBinding SnapsToDevicePixels}' />
    </Grid>
    <ControlTemplate.Triggers>
      <Trigger Property='IsMouseOver' Value='True'>
        <Setter TargetName='bd' Property='Background' Value='{StaticResource StcDark.ControlHover}' />
      </Trigger>
      <Trigger Property='IsSelected' Value='True'>
        <Setter Property='Panel.ZIndex' Value='1' />
        <Setter Property='Margin' Value='-2,-2,-2,0' />
        <Setter TargetName='bd' Property='Background' Value='{StaticResource StcDark.Window}' />
        <Setter TargetName='bd' Property='BorderBrush' Value='{StaticResource StcDark.BorderHover}' />
      </Trigger>
      <Trigger Property='IsEnabled' Value='False'>
        <Setter TargetName='cp' Property='TextElement.Foreground' Value='{StaticResource StcDark.TextDim}' />
      </Trigger>
    </ControlTemplate.Triggers>
  </ControlTemplate>

  <Style TargetType='{x:Type TabControl}'>
    <Style.Triggers>
      <DataTrigger Binding='{DARK}' Value='True'>
        <Setter Property='Background' Value='{StaticResource StcDark.Window}' />
        <Setter Property='Foreground' Value='{StaticResource StcDark.Text}' />
        <Setter Property='BorderBrush' Value='{StaticResource StcDark.BorderHover}' />
      </DataTrigger>
    </Style.Triggers>
  </Style>

  <Style TargetType='{x:Type TabItem}'>
    <Style.Triggers>
      <DataTrigger Binding='{DARK}' Value='True'>
        <Setter Property='Background' Value='{StaticResource StcDark.Control}' />
        <Setter Property='Foreground' Value='{StaticResource StcDark.Text}' />
        <Setter Property='BorderBrush' Value='{StaticResource StcDark.Border}' />
        <Setter Property='Template' Value='{StaticResource StcDark.TabItemTemplate}' />
      </DataTrigger>
    </Style.Triggers>
  </Style>

  <!-- ===== メニュー ===== -->
  <ControlTemplate x:Key='StcDark.MenuItemTemplate' TargetType='{x:Type MenuItem}'>
    <Border x:Name='bd' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}'
            BorderThickness='{TemplateBinding BorderThickness}' SnapsToDevicePixels='True'>
      <Grid>
        <Grid.ColumnDefinitions>
          <ColumnDefinition Width='Auto' SharedSizeGroup='StcMenuIcon' />
          <ColumnDefinition Width='*' />
          <ColumnDefinition Width='Auto' SharedSizeGroup='StcMenuGesture' />
          <ColumnDefinition Width='Auto' />
        </Grid.ColumnDefinitions>
        <Grid x:Name='iconArea' Width='24'>
          <ContentPresenter x:Name='icon' ContentSource='Icon' Width='16' Height='16' Margin='3'
                            HorizontalAlignment='Center' VerticalAlignment='Center' />
          <Path x:Name='check' Visibility='Collapsed' HorizontalAlignment='Center' VerticalAlignment='Center'
                Fill='{StaticResource StcDark.Glyph}'
                Data='F1 M 10.0,1.2 L 4.7,9.1 L 4.5,9.1 L 0,5.2 L 1.3,3.5 L 4.3,6.1 L 8.3,0 L 10.0,1.2 Z' />
        </Grid>
        <ContentPresenter x:Name='header' Grid.Column='1' ContentSource='Header' RecognizesAccessKey='True'
                          Margin='4,3,8,3' VerticalAlignment='Center' SnapsToDevicePixels='{TemplateBinding SnapsToDevicePixels}' />
        <TextBlock x:Name='gesture' Grid.Column='2' Text='{TemplateBinding InputGestureText}' Margin='16,3,4,3'
                   VerticalAlignment='Center' Foreground='{StaticResource StcDark.TextDim}' />
        <Grid x:Name='arrowArea' Grid.Column='3' Width='18'>
          <Path x:Name='arrow' Visibility='Collapsed' HorizontalAlignment='Center' VerticalAlignment='Center'
                Fill='{StaticResource StcDark.Glyph}' Data='M 0,0 L 4,3.5 L 0,7 Z' />
        </Grid>
        <Popup x:Name='PART_Popup' Placement='Right' HorizontalOffset='-2' VerticalOffset='-3' AllowsTransparency='True' Focusable='False'
               IsOpen='{Binding IsSubmenuOpen, RelativeSource={RelativeSource TemplatedParent}}'
               PopupAnimation='{DynamicResource {x:Static SystemParameters.MenuPopupAnimationKey}}'>
          <Border Background='{StaticResource StcDark.Menu}' BorderBrush='{StaticResource StcDark.Border}' BorderThickness='1' Padding='2'>
            <ScrollViewer CanContentScroll='True' VerticalScrollBarVisibility='Auto' HorizontalScrollBarVisibility='Disabled'>
              <ItemsPresenter KeyboardNavigation.DirectionalNavigation='Cycle' KeyboardNavigation.TabNavigation='Cycle'
                              Grid.IsSharedSizeScope='True' />
            </ScrollViewer>
          </Border>
        </Popup>
      </Grid>
    </Border>
    <ControlTemplate.Triggers>
      <Trigger Property='Icon' Value='{x:Null}'>
        <Setter TargetName='icon' Property='Visibility' Value='Collapsed' />
      </Trigger>
      <Trigger Property='IsChecked' Value='True'>
        <Setter TargetName='check' Property='Visibility' Value='Visible' />
        <Setter TargetName='icon' Property='Visibility' Value='Collapsed' />
      </Trigger>
      <Trigger Property='InputGestureText' Value=''>
        <Setter TargetName='gesture' Property='Visibility' Value='Collapsed' />
      </Trigger>
      <Trigger Property='Role' Value='SubmenuHeader'>
        <Setter TargetName='arrow' Property='Visibility' Value='Visible' />
        <Setter TargetName='gesture' Property='Visibility' Value='Collapsed' />
      </Trigger>
      <Trigger Property='Role' Value='TopLevelHeader'>
        <Setter TargetName='iconArea' Property='Visibility' Value='Collapsed' />
        <Setter TargetName='gesture' Property='Visibility' Value='Collapsed' />
        <Setter TargetName='arrowArea' Property='Visibility' Value='Collapsed' />
        <Setter TargetName='header' Property='Margin' Value='6,0,6,0' />
        <Setter TargetName='PART_Popup' Property='Placement' Value='Bottom' />
        <Setter TargetName='PART_Popup' Property='HorizontalOffset' Value='0' />
        <Setter TargetName='PART_Popup' Property='VerticalOffset' Value='0' />
      </Trigger>
      <Trigger Property='Role' Value='TopLevelItem'>
        <Setter TargetName='iconArea' Property='Visibility' Value='Collapsed' />
        <Setter TargetName='gesture' Property='Visibility' Value='Collapsed' />
        <Setter TargetName='arrowArea' Property='Visibility' Value='Collapsed' />
        <Setter TargetName='header' Property='Margin' Value='6,0,6,0' />
      </Trigger>
      <Trigger Property='IsHighlighted' Value='True'>
        <Setter TargetName='bd' Property='Background' Value='{StaticResource StcDark.MenuHover}' />
      </Trigger>
      <Trigger Property='IsSubmenuOpen' Value='True'>
        <Setter TargetName='bd' Property='Background' Value='{StaticResource StcDark.MenuHover}' />
      </Trigger>
      <Trigger Property='IsEnabled' Value='False'>
        <Setter TargetName='header' Property='TextElement.Foreground' Value='{StaticResource StcDark.TextDim}' />
        <Setter TargetName='check' Property='Fill' Value='{StaticResource StcDark.TextDim}' />
        <Setter TargetName='arrow' Property='Fill' Value='{StaticResource StcDark.TextDim}' />
        <Setter TargetName='icon' Property='Opacity' Value='0.5' />
      </Trigger>
    </ControlTemplate.Triggers>
  </ControlTemplate>

  <ControlTemplate x:Key='StcDark.ContextMenuTemplate' TargetType='{x:Type ContextMenu}'>
    <Border Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}'
            BorderThickness='{TemplateBinding BorderThickness}' Padding='2' SnapsToDevicePixels='True'>
      <ScrollViewer CanContentScroll='True' VerticalScrollBarVisibility='Auto' HorizontalScrollBarVisibility='Disabled'>
        <ItemsPresenter KeyboardNavigation.DirectionalNavigation='Cycle' Grid.IsSharedSizeScope='True'
                        SnapsToDevicePixels='{TemplateBinding SnapsToDevicePixels}' />
      </ScrollViewer>
    </Border>
  </ControlTemplate>

  <Style TargetType='{x:Type Menu}'>
    <Style.Triggers>
      <DataTrigger Binding='{DARK}' Value='True'>
        <Setter Property='Background' Value='{StaticResource StcDark.Menu}' />
        <Setter Property='Foreground' Value='{StaticResource StcDark.Text}' />
      </DataTrigger>
    </Style.Triggers>
  </Style>

  <Style TargetType='{x:Type MenuItem}'>
    <Style.Triggers>
      <DataTrigger Binding='{DARK}' Value='True'>
        <Setter Property='Foreground' Value='{StaticResource StcDark.Text}' />
        <Setter Property='Template' Value='{StaticResource StcDark.MenuItemTemplate}' />
      </DataTrigger>
    </Style.Triggers>
  </Style>

  <Style TargetType='{x:Type ContextMenu}'>
    <Style.Triggers>
      <DataTrigger Binding='{DARK}' Value='True'>
        <Setter Property='Background' Value='{StaticResource StcDark.Menu}' />
        <Setter Property='Foreground' Value='{StaticResource StcDark.Text}' />
        <Setter Property='BorderBrush' Value='{StaticResource StcDark.Border}' />
        <Setter Property='Template' Value='{StaticResource StcDark.ContextMenuTemplate}' />
      </DataTrigger>
    </Style.Triggers>
  </Style>

  <!-- ===== スクロールバー ===== -->
  <Style x:Key='StcDark.ScrollPageButton' TargetType='{x:Type RepeatButton}'>
    <Setter Property='OverridesDefaultStyle' Value='True' />
    <Setter Property='Focusable' Value='False' />
    <Setter Property='IsTabStop' Value='False' />
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='{x:Type RepeatButton}'>
          <Border Background='Transparent' />
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key='StcDark.ScrollArrowButton' TargetType='{x:Type RepeatButton}'>
    <Setter Property='OverridesDefaultStyle' Value='True' />
    <Setter Property='Focusable' Value='False' />
    <Setter Property='IsTabStop' Value='False' />
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='{x:Type RepeatButton}'>
          <Border x:Name='bd' Background='Transparent' SnapsToDevicePixels='True'>
            <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center' />
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'>
              <Setter TargetName='bd' Property='Background' Value='{StaticResource StcDark.ControlHover}' />
            </Trigger>
            <Trigger Property='IsPressed' Value='True'>
              <Setter TargetName='bd' Property='Background' Value='{StaticResource StcDark.ControlPressed}' />
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key='StcDark.ScrollThumb' TargetType='{x:Type Thumb}'>
    <Setter Property='OverridesDefaultStyle' Value='True' />
    <Setter Property='IsTabStop' Value='False' />
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='{x:Type Thumb}'>
          <Border x:Name='bd' Background='{StaticResource StcDark.Thumb}' SnapsToDevicePixels='True' />
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'>
              <Setter TargetName='bd' Property='Background' Value='{StaticResource StcDark.ThumbHover}' />
            </Trigger>
            <Trigger Property='IsDragging' Value='True'>
              <Setter TargetName='bd' Property='Background' Value='{StaticResource StcDark.ThumbPressed}' />
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <ControlTemplate x:Key='StcDark.VerticalScrollBar' TargetType='{x:Type ScrollBar}'>
    <Grid Background='{StaticResource StcDark.Header}' SnapsToDevicePixels='True'>
      <Grid.RowDefinitions>
        <RowDefinition MaxHeight='{DynamicResource {x:Static SystemParameters.VerticalScrollBarButtonHeightKey}}' />
        <RowDefinition Height='0.00001*' />
        <RowDefinition MaxHeight='{DynamicResource {x:Static SystemParameters.VerticalScrollBarButtonHeightKey}}' />
      </Grid.RowDefinitions>
      <RepeatButton Grid.Row='0' Command='{x:Static ScrollBar.LineUpCommand}' Style='{StaticResource StcDark.ScrollArrowButton}'>
        <Path Fill='{StaticResource StcDark.TextDim}' Data='M 0,4 L 3.5,0 L 7,4 Z' />
      </RepeatButton>
      <Track x:Name='PART_Track' Grid.Row='1' IsDirectionReversed='True'>
        <Track.DecreaseRepeatButton>
          <RepeatButton Command='{x:Static ScrollBar.PageUpCommand}' Style='{StaticResource StcDark.ScrollPageButton}' />
        </Track.DecreaseRepeatButton>
        <Track.IncreaseRepeatButton>
          <RepeatButton Command='{x:Static ScrollBar.PageDownCommand}' Style='{StaticResource StcDark.ScrollPageButton}' />
        </Track.IncreaseRepeatButton>
        <Track.Thumb>
          <Thumb Margin='4,0,4,0' Style='{StaticResource StcDark.ScrollThumb}' />
        </Track.Thumb>
      </Track>
      <RepeatButton Grid.Row='2' Command='{x:Static ScrollBar.LineDownCommand}' Style='{StaticResource StcDark.ScrollArrowButton}'>
        <Path Fill='{StaticResource StcDark.TextDim}' Data='M 0,0 L 7,0 L 3.5,4 Z' />
      </RepeatButton>
    </Grid>
  </ControlTemplate>

  <ControlTemplate x:Key='StcDark.HorizontalScrollBar' TargetType='{x:Type ScrollBar}'>
    <Grid Background='{StaticResource StcDark.Header}' SnapsToDevicePixels='True'>
      <Grid.ColumnDefinitions>
        <ColumnDefinition MaxWidth='{DynamicResource {x:Static SystemParameters.HorizontalScrollBarButtonWidthKey}}' />
        <ColumnDefinition Width='0.00001*' />
        <ColumnDefinition MaxWidth='{DynamicResource {x:Static SystemParameters.HorizontalScrollBarButtonWidthKey}}' />
      </Grid.ColumnDefinitions>
      <RepeatButton Grid.Column='0' Command='{x:Static ScrollBar.LineLeftCommand}' Style='{StaticResource StcDark.ScrollArrowButton}'>
        <Path Fill='{StaticResource StcDark.TextDim}' Data='M 4,0 L 0,3.5 L 4,7 Z' />
      </RepeatButton>
      <Track x:Name='PART_Track' Grid.Column='1'>
        <Track.DecreaseRepeatButton>
          <RepeatButton Command='{x:Static ScrollBar.PageLeftCommand}' Style='{StaticResource StcDark.ScrollPageButton}' />
        </Track.DecreaseRepeatButton>
        <Track.IncreaseRepeatButton>
          <RepeatButton Command='{x:Static ScrollBar.PageRightCommand}' Style='{StaticResource StcDark.ScrollPageButton}' />
        </Track.IncreaseRepeatButton>
        <Track.Thumb>
          <Thumb Margin='0,4,0,4' Style='{StaticResource StcDark.ScrollThumb}' />
        </Track.Thumb>
      </Track>
      <RepeatButton Grid.Column='2' Command='{x:Static ScrollBar.LineRightCommand}' Style='{StaticResource StcDark.ScrollArrowButton}'>
        <Path Fill='{StaticResource StcDark.TextDim}' Data='M 0,0 L 4,3.5 L 0,7 Z' />
      </RepeatButton>
    </Grid>
  </ControlTemplate>

  <Style TargetType='{x:Type ScrollBar}'>
    <Style.Triggers>
      <DataTrigger Binding='{DARK}' Value='True'>
        <Setter Property='Template' Value='{StaticResource StcDark.VerticalScrollBar}' />
      </DataTrigger>
      <MultiDataTrigger>
        <MultiDataTrigger.Conditions>
          <Condition Binding='{DARK}' Value='True' />
          <Condition Binding='{Binding Orientation, RelativeSource={RelativeSource Self}}' Value='Horizontal' />
        </MultiDataTrigger.Conditions>
        <Setter Property='Template' Value='{StaticResource StcDark.HorizontalScrollBar}' />
      </MultiDataTrigger>
    </Style.Triggers>
  </Style>

  <!-- ===== その他(色だけ) ===== -->
  <Style TargetType='{x:Type Label}'>
    <Style.Triggers>
      <DataTrigger Binding='{DARK}' Value='True'>
        <Setter Property='Foreground' Value='{StaticResource StcDark.Text}' />
      </DataTrigger>
    </Style.Triggers>
  </Style>

  <!-- 標準の GroupBox は枠の内外に白い線が直書きされているので、同じ寸法で白い線だけ抜いたもの -->
  <BorderGapMaskConverter x:Key='StcDark.BorderGapMask' />
  <ControlTemplate x:Key='StcDark.GroupBoxTemplate' TargetType='{x:Type GroupBox}'>
    <Grid SnapsToDevicePixels='True'>
      <Grid.ColumnDefinitions>
        <ColumnDefinition Width='6' />
        <ColumnDefinition Width='Auto' />
        <ColumnDefinition Width='*' />
        <ColumnDefinition Width='6' />
      </Grid.ColumnDefinitions>
      <Grid.RowDefinitions>
        <RowDefinition Height='Auto' />
        <RowDefinition Height='Auto' />
        <RowDefinition Height='*' />
        <RowDefinition Height='6' />
      </Grid.RowDefinitions>
      <Border Grid.Row='1' Grid.RowSpan='3' Grid.ColumnSpan='4' CornerRadius='4' BorderBrush='Transparent'
              BorderThickness='{TemplateBinding BorderThickness}' Background='{TemplateBinding Background}' />
      <Border Grid.Row='1' Grid.RowSpan='3' Grid.ColumnSpan='4' CornerRadius='4' BorderBrush='Transparent'
              BorderThickness='{TemplateBinding BorderThickness}'>
        <Border.OpacityMask>
          <MultiBinding Converter='{StaticResource StcDark.BorderGapMask}' ConverterParameter='7'>
            <Binding ElementName='Header' Path='ActualWidth' />
            <Binding Path='ActualWidth' RelativeSource='{RelativeSource Self}' />
            <Binding Path='ActualHeight' RelativeSource='{RelativeSource Self}' />
          </MultiBinding>
        </Border.OpacityMask>
        <Border BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='3'>
          <Border BorderBrush='Transparent' BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='2' />
        </Border>
      </Border>
      <Border x:Name='Header' Grid.Row='0' Grid.RowSpan='2' Grid.Column='1' Padding='3,1,3,0'>
        <ContentPresenter ContentSource='Header' RecognizesAccessKey='True' SnapsToDevicePixels='{TemplateBinding SnapsToDevicePixels}' />
      </Border>
      <ContentPresenter Grid.Row='2' Grid.Column='1' Grid.ColumnSpan='2' Margin='{TemplateBinding Padding}'
                        SnapsToDevicePixels='{TemplateBinding SnapsToDevicePixels}' />
    </Grid>
  </ControlTemplate>

  <Style TargetType='{x:Type GroupBox}'>
    <Style.Triggers>
      <DataTrigger Binding='{DARK}' Value='True'>
        <Setter Property='Foreground' Value='{StaticResource StcDark.Text}' />
        <Setter Property='BorderBrush' Value='{StaticResource StcDark.Border}' />
        <Setter Property='Template' Value='{StaticResource StcDark.GroupBoxTemplate}' />
      </DataTrigger>
    </Style.Triggers>
  </Style>

  <Style TargetType='{x:Type Expander}'>
    <Style.Triggers>
      <DataTrigger Binding='{DARK}' Value='True'>
        <Setter Property='Foreground' Value='{StaticResource StcDark.Text}' />
      </DataTrigger>
    </Style.Triggers>
  </Style>

  <Style TargetType='{x:Type ToolTip}'>
    <Style.Triggers>
      <DataTrigger Binding='{DARK}' Value='True'>
        <Setter Property='Background' Value='{StaticResource StcDark.Header}' />
        <Setter Property='Foreground' Value='{StaticResource StcDark.Text}' />
        <Setter Property='BorderBrush' Value='{StaticResource StcDark.Border}' />
      </DataTrigger>
    </Style.Triggers>
  </Style>

  <Style TargetType='{x:Type StatusBar}'>
    <Style.Triggers>
      <DataTrigger Binding='{DARK}' Value='True'>
        <Setter Property='Background' Value='{StaticResource StcDark.Header}' />
        <Setter Property='Foreground' Value='{StaticResource StcDark.Text}' />
      </DataTrigger>
    </Style.Triggers>
  </Style>

  <Style TargetType='{x:Type ToolBarTray}'>
    <Style.Triggers>
      <DataTrigger Binding='{DARK}' Value='True'>
        <Setter Property='Background' Value='{StaticResource StcDark.Header}' />
      </DataTrigger>
    </Style.Triggers>
  </Style>

  <Style TargetType='{x:Type ToolBar}'>
    <Style.Triggers>
      <DataTrigger Binding='{DARK}' Value='True'>
        <Setter Property='Background' Value='{StaticResource StcDark.Header}' />
        <Setter Property='Foreground' Value='{StaticResource StcDark.Text}' />
      </DataTrigger>
    </Style.Triggers>
  </Style>

  <Style TargetType='{x:Type ProgressBar}'>
    <Style.Triggers>
      <DataTrigger Binding='{DARK}' Value='True'>
        <Setter Property='Background' Value='{StaticResource StcDark.Input}' />
        <Setter Property='BorderBrush' Value='{StaticResource StcDark.Border}' />
      </DataTrigger>
    </Style.Triggers>
  </Style>

  <Style TargetType='{x:Type DatePicker}'>
    <Style.Triggers>
      <DataTrigger Binding='{DARK}' Value='True'>
        <Setter Property='Background' Value='{StaticResource StcDark.Input}' />
        <Setter Property='Foreground' Value='{StaticResource StcDark.Text}' />
        <Setter Property='BorderBrush' Value='{StaticResource StcDark.Border}' />
      </DataTrigger>
    </Style.Triggers>
  </Style>

  <Style TargetType='{x:Type Hyperlink}'>
    <Style.Triggers>
      <DataTrigger Binding='{DARK}' Value='True'>
        <Setter Property='Foreground' Value='{StaticResource StcDark.Link}' />
      </DataTrigger>
    </Style.Triggers>
  </Style>
</ResourceDictionary>";

        private const Int32 SysMenuIdDarkMode = 0x1020;   // 16の倍数かつ0xF000未満(WpfDataFolderMenuは0x1000、EventRecorderのキーバインドは0x1010)
        private const UInt32 MF_STRING = 0x0;
        private const UInt32 MF_SEPARATOR = 0x800;
        private const UInt32 MF_BYCOMMAND = 0x0;
        private const UInt32 MF_CHECKED = 0x8;
        private const UInt32 MF_UNCHECKED = 0x0;
        private const UInt32 SC_CLOSE = 0xF060;
        private const Int32 WM_SYSCOMMAND = 0x112;
        private const Int32 DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        private const Int32 DWMWA_USE_IMMERSIVE_DARK_MODE_OLD = 19;
        private const UInt32 SWP_NOSIZE = 0x1;
        private const UInt32 SWP_NOMOVE = 0x2;
        private const UInt32 SWP_NOZORDER = 0x4;
        private const UInt32 SWP_NOACTIVATE = 0x10;
        private const UInt32 SWP_FRAMECHANGED = 0x20;

        [DllImport("user32.dll")]
        private static extern IntPtr GetSystemMenu(IntPtr hWnd, Boolean bRevert);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern Boolean AppendMenu(IntPtr hMenu, UInt32 uFlags, UIntPtr uIDNewItem, String lpNewItem);

        [DllImport("user32.dll")]
        private static extern Int32 GetMenuItemCount(IntPtr hMenu);

        [DllImport("user32.dll")]
        private static extern UInt32 GetMenuItemID(IntPtr hMenu, Int32 nPos);

        [DllImport("user32.dll")]
        private static extern UInt32 CheckMenuItem(IntPtr hMenu, Int32 uIDCheckItem, UInt32 uCheck);

        [DllImport("user32.dll")]
        private static extern Boolean SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, Int32 x, Int32 y, Int32 cx, Int32 cy, UInt32 uFlags);

        [DllImport("dwmapi.dll")]
        private static extern Int32 DwmSetWindowAttribute(IntPtr hwnd, Int32 attr, ref Int32 attrValue, Int32 attrSize);

        [DllImport("uxtheme.dll", EntryPoint = "#135")]
        private static extern Int32 SetPreferredAppMode(Int32 appMode);

        [DllImport("uxtheme.dll", EntryPoint = "#136")]
        private static extern void FlushMenuThemes();
    }
}
