// WPF版の複数選択リスト(ListBox/ListView)に、マウスドラッグでの範囲選択の拡張を足す拡張コントロール。
// WinForms版([[_Common/ListBoxEx.cs]])と同じ動きにそろえてある。
// 標準のWPFのListBoxはExtendedでもドラッグするとポインタ下の1行しか選択されず、
// リストの外へ出ても選択が広がらないため、複数のツールで同じ要件が出ていた。
//
// ■挙動(SelectionMode=Extendedのときだけ有効。Single/Multipleは標準のまま)
//  1. 左クリックした行からドラッグした方向の行まで、選択範囲を広げる(戻せば縮む)
//  2. Ctrlを押しながらドラッグすると、すでに選択されている行を保ったまま1.の範囲を足す
//     (Ctrl+クリックだけ(ドラッグ無し)のときは、その行の選択を入れ替える)
//  3. リストの上下の外までドラッグすると、自動でスクロールしながら選択を広げ続ける
//     (マウスを止めていてもスクロールし続ける。外へ出すほど速い)
// Shift+クリック・ダブルクリック・行の中のボタンやテキストボックスの操作は標準の動きのまま。
//
// ■使い方
//   XAML:  xmlns:stc="clr-namespace:StandardTemplate.Wpf"
//          <stc:ListBoxEx SelectionMode="Extended" ... />   (ListViewなら stc:ListViewEx)
//   素のListBox/ListViewに後から付けたいときは添付プロパティでもよい:
//          <ListBox stc:ListBoxDragSelect.Enabled="True" SelectionMode="Extended" />
// ListBoxEx/ListViewExはListBox/ListView用の暗黙のスタイル(App.xamlなどのTargetType=ListBox)も引き継ぐ。
//
// ■仕組み
// ListBox(ListViewはその派生)のPreviewMouseLeftButtonDown/MouseMove/LeftButtonUpを横取りして選択を自前で決める。
// 行の位置はヒットテストで求め、リストの外ではスクロール量(論理スクロールなら先頭行・末尾行)から求める。
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace StandardTemplate.Wpf
{
    public class ListBoxEx : ListBox
    {
        public ListBoxEx()
        {
            ListBoxDragSelect.Initialize(this);
            ListBoxDragSelect.SetEnabled(this, true);
        }
    }

    public class ListViewEx : ListView
    {
        public ListViewEx()
        {
            ListBoxDragSelect.Initialize(this);
            ListBoxDragSelect.SetEnabled(this, true);
        }
    }

    public static class ListBoxDragSelect
    {
        public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
            "Enabled", typeof(Boolean), typeof(ListBoxDragSelect), new PropertyMetadata(false, OnEnabledChanged));

        public static Boolean GetEnabled(DependencyObject d) { return (Boolean)d.GetValue(EnabledProperty); }
        public static void SetEnabled(DependencyObject d, Boolean value) { d.SetValue(EnabledProperty, value); }

        // 派生クラス(ListBoxEx/ListViewEx)用。標準のListBox/ListViewにかかる暗黙のスタイルは
        // 派生型には自動では効かないため、元の型のスタイルを参照させる(XAMLで明示のStyleがあればそちらが優先される)
        internal static void Initialize(ListBox listBox)
        {
            Type baseType = listBox is ListView ? typeof(ListView) : typeof(ListBox);
            listBox.SetResourceReference(FrameworkElement.StyleProperty, baseType);
        }

        private static readonly DependencyProperty StateProperty = DependencyProperty.RegisterAttached(
            "State", typeof(DragState), typeof(ListBoxDragSelect));

        private static void OnEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            ListBox listBox = d as ListBox;
            if (listBox == null)
            {
                return;
            }

            DragState state = (DragState)listBox.GetValue(StateProperty);
            if ((Boolean)e.NewValue)
            {
                if (state == null)
                {
                    listBox.SetValue(StateProperty, new DragState(listBox));
                }
            }
            else if (state != null)
            {
                state.Detach();
                listBox.ClearValue(StateProperty);
            }
        }

        private sealed class DragState
        {
            // 自動スクロールの間隔(ミリ秒)と、1回で進める最大の行数
            private const int ScrollIntervalMsec = 40;
            private const int MaxScrollStep = 5;
            // 物理(ピクセル)スクロールのときの1行ぶんの目安
            private const double PixelLine = 16.0;

            private readonly ListBox _list;
            private readonly DispatcherTimer _timer;
            private readonly HashSet<int> _baseSelected = new HashSet<int>();
            private Boolean _dragging;
            private Boolean _ctrl;
            private Boolean _moved;
            private int _anchor;
            private int _current;

            public DragState(ListBox list)
            {
                _list = list;
                _timer = new DispatcherTimer(DispatcherPriority.Input);
                _timer.Interval = TimeSpan.FromMilliseconds(ScrollIntervalMsec);
                _timer.Tick += Timer_Tick;
                _list.PreviewMouseLeftButtonDown += List_PreviewMouseLeftButtonDown;
                _list.MouseMove += List_MouseMove;
                _list.PreviewMouseLeftButtonUp += List_PreviewMouseLeftButtonUp;
                _list.LostMouseCapture += List_LostMouseCapture;
            }

            public void Detach()
            {
                Stop();
                _list.PreviewMouseLeftButtonDown -= List_PreviewMouseLeftButtonDown;
                _list.MouseMove -= List_MouseMove;
                _list.PreviewMouseLeftButtonUp -= List_PreviewMouseLeftButtonUp;
                _list.LostMouseCapture -= List_LostMouseCapture;
            }

            private void List_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
            {
                if (_list.SelectionMode != SelectionMode.Extended || e.ClickCount != 1)
                {
                    return;
                }
                // Shift+クリックは標準の範囲選択に任せる
                if ((Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift)
                {
                    return;
                }

                ListBoxItem item = FindItem(e.OriginalSource as DependencyObject);
                if (item == null)
                {
                    return;
                }
                int index = _list.ItemContainerGenerator.IndexFromContainer(item);
                if (index < 0)
                {
                    return;
                }

                _ctrl = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
                _baseSelected.Clear();
                if (_ctrl)
                {
                    foreach (object selected in _list.SelectedItems)
                    {
                        int i = _list.Items.IndexOf(selected);
                        if (i >= 0)
                        {
                            _baseSelected.Add(i);
                        }
                    }
                }
                else
                {
                    _list.SelectedItems.Clear();
                }
                if (!_list.SelectedItems.Contains(_list.Items[index]))
                {
                    _list.SelectedItems.Add(_list.Items[index]);
                }

                _anchor = index;
                _current = index;
                _moved = false;
                _dragging = true;
                item.Focus();
                _list.CaptureMouse();
                _timer.Start();
                e.Handled = true;
            }

            private void List_MouseMove(object sender, MouseEventArgs e)
            {
                if (!_dragging)
                {
                    return;
                }
                if (e.LeftButton != MouseButtonState.Pressed)
                {
                    // ボタンを離したのを見逃したとき(キャプチャが外れた等)
                    Stop();
                    return;
                }
                Update(e.GetPosition(_list));
            }

            private void List_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
            {
                if (!_dragging)
                {
                    return;
                }

                Update(e.GetPosition(_list));
                // Ctrl+クリックだけ(動かしていない)で、元から選ばれていた行なら選択を外す
                if (_ctrl && !_moved && _baseSelected.Contains(_anchor))
                {
                    _list.SelectedItems.Remove(_list.Items[_anchor]);
                }
                Stop();
                e.Handled = true;
            }

            private void List_LostMouseCapture(object sender, MouseEventArgs e)
            {
                if (_dragging && !ReferenceEquals(Mouse.Captured, _list))
                {
                    Stop();
                }
            }

            private void Stop()
            {
                _dragging = false;
                _timer.Stop();
                _baseSelected.Clear();
                if (ReferenceEquals(Mouse.Captured, _list))
                {
                    _list.ReleaseMouseCapture();
                }
            }

            // マウスがリストの上下の外にあるあいだ、スクロールしながら選択を広げ続ける
            private void Timer_Tick(object sender, EventArgs e)
            {
                if (!_dragging)
                {
                    _timer.Stop();
                    return;
                }

                Point p = Mouse.GetPosition(_list);
                ScrollViewer sv = FindScrollViewer(_list);
                if (sv == null || (0 <= p.Y && p.Y < _list.ActualHeight))
                {
                    return;
                }

                double unit = sv.CanContentScroll ? 1.0 : PixelLine;
                double dist = (p.Y < 0 ? -p.Y : p.Y - _list.ActualHeight);
                double step = Math.Min(MaxScrollStep, 1 + Math.Floor(dist / (PixelLine * 2))) * unit;
                sv.ScrollToVerticalOffset(p.Y < 0 ? sv.VerticalOffset - step : sv.VerticalOffset + step);
                _list.UpdateLayout();
                Update(p);
            }

            // マウス位置(リスト基準)に合わせて、アンカー〜その行の範囲へ選択を更新する
            private void Update(Point p)
            {
                int index = IndexFromPoint(p);
                if (index < 0 || index == _current)
                {
                    return;
                }

                int oldCurrent = _current;
                _current = index;
                _moved = true;

                int rangeLow = Math.Min(_anchor, index);
                int rangeHigh = Math.Max(_anchor, index);
                int from = Math.Min(rangeLow, Math.Min(_anchor, oldCurrent));
                int to = Math.Max(rangeHigh, Math.Max(_anchor, oldCurrent));
                for (int i = from; i <= to && i < _list.Items.Count; i++)
                {
                    Boolean want = (rangeLow <= i && i <= rangeHigh) || _baseSelected.Contains(i);
                    object item = _list.Items[i];
                    Boolean selected = _list.SelectedItems.Contains(item);
                    if (want && !selected)
                    {
                        _list.SelectedItems.Add(item);
                    }
                    else if (!want && selected)
                    {
                        _list.SelectedItems.Remove(item);
                    }
                }

                ListBoxItem container = _list.ItemContainerGenerator.ContainerFromIndex(index) as ListBoxItem;
                if (container != null)
                {
                    container.Focus();
                }
            }

            // リスト基準の座標が指す行。リストの外は上端/下端の行にそろえる。決められないときは-1
            private int IndexFromPoint(Point p)
            {
                int count = _list.Items.Count;
                if (count == 0)
                {
                    return -1;
                }

                double height = _list.ActualHeight;
                double x = Math.Max(4, Math.Min(p.X, Math.Max(4, _list.ActualWidth / 2)));
                double y = Math.Max(1, Math.Min(p.Y, height - 2));
                ListBoxItem item = null;
                HitTestResult hit = VisualTreeHelper.HitTest(_list, new Point(x, y));
                if (hit != null)
                {
                    item = FindItem(hit.VisualHit);
                }
                if (item != null && p.Y >= 0 && p.Y < height)
                {
                    int found = _list.ItemContainerGenerator.IndexFromContainer(item);
                    if (found >= 0)
                    {
                        return found;
                    }
                }

                // 外、または行の無い所(ヘッダー・最後の行より下の空白)。見えている範囲の端の行にする
                ScrollViewer sv = FindScrollViewer(_list);
                Boolean upper = p.Y < height / 2;
                if (sv != null && sv.CanContentScroll && sv.ScrollableHeight > 0)
                {
                    int first = (int)Math.Floor(sv.VerticalOffset);
                    int last = (int)Math.Floor(sv.VerticalOffset + sv.ViewportHeight) - 1;
                    return Math.Max(0, Math.Min(count - 1, upper ? first : last));
                }
                if (item != null)
                {
                    int found = _list.ItemContainerGenerator.IndexFromContainer(item);
                    if (found >= 0)
                    {
                        return found;
                    }
                }
                return upper ? 0 : count - 1;
            }

            // 行(ListBoxItem)を探す。行の中のボタン・テキストボックス等の操作は対象外(nullを返す)
            private ListBoxItem FindItem(DependencyObject source)
            {
                DependencyObject current = source;
                while (current != null && !ReferenceEquals(current, _list))
                {
                    if (current is ButtonBase || current is TextBoxBase || current is ScrollBar || current is GridViewColumnHeader)
                    {
                        return null;
                    }
                    ListBoxItem item = current as ListBoxItem;
                    if (item != null)
                    {
                        return ReferenceEquals(ItemsControl.ItemsControlFromItemContainer(item), _list) ? item : null;
                    }
                    current = GetParent(current);
                }
                return null;
            }

            private static DependencyObject GetParent(DependencyObject d)
            {
                if (d is Visual || d is System.Windows.Media.Media3D.Visual3D)
                {
                    return VisualTreeHelper.GetParent(d);
                }
                // Run等のContentElementは論理ツリーで親をたどる
                return LogicalTreeHelper.GetParent(d);
            }

            private static ScrollViewer FindScrollViewer(DependencyObject root)
            {
                int n = VisualTreeHelper.GetChildrenCount(root);
                for (int i = 0; i < n; i++)
                {
                    DependencyObject child = VisualTreeHelper.GetChild(root, i);
                    ScrollViewer sv = child as ScrollViewer;
                    if (sv != null)
                    {
                        return sv;
                    }
                    sv = FindScrollViewer(child);
                    if (sv != null)
                    {
                        return sv;
                    }
                }
                return null;
            }
        }
    }
}
