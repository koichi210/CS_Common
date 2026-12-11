// 標準のListBox(SelectionMode=MultiExtended)に、マウスドラッグでの範囲選択の拡張を足した拡張コントロール。
// 複数ツールで同じ要件があったため、_Commonに置いて使い回す。
//
// ■挙動(MultiExtendedのときだけ有効。それ以外のSelectionModeは標準のまま)
//  1. 左クリックした行からドラッグした方向の行まで、選択範囲を広げる(戻せば縮む)
//  2. Ctrlを押しながらドラッグすると、すでに選択されている行を保ったまま1.の範囲を足す
//     (Ctrl+クリックだけ(ドラッグ無し)のときは、その行の選択を入れ替える)
//  3. リストの上下の外までドラッグすると、自動でスクロールしながら選択を広げ続ける
//     (マウスを止めていてもスクロールし続ける。標準のListBoxは外へ出ると選択が広がらなかった)
// Shift+クリックは標準の動きのまま。DragSelectEnabledをfalseにすると全て標準の動きに戻る。
//
// ■実装メモ
// 標準のListBoxは左ボタン操作をWM_LBUTTONDOWN/MOUSEMOVE/LBUTTONUPの中で自前処理するため、
// 派生側で選択を上書きできない。そこでWndProcでこれらを横取りし、選択は自前で決める。
// 横取りしたときはキー操作の起点が古いままにならないよう、LB_SETANCHORINDEX/LB_SETCARETINDEXで起点を合わせる。
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace StandardTemplate
{
    public class ListBoxEx : ListBox
    {
        private const int WM_MOUSEMOVE = 0x0200;
        private const int WM_LBUTTONDOWN = 0x0201;
        private const int WM_LBUTTONUP = 0x0202;
        private const int WM_CAPTURECHANGED = 0x0215;
        private const int LB_SETANCHORINDEX = 0x019C;
        private const int LB_SETCARETINDEX = 0x019E;

        // 自動スクロールの間隔(ミリ秒)と、1回で進める最大の行数
        private const int ScrollIntervalMsec = 40;
        private const int MaxScrollStep = 5;

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        // falseにするとドラッグ範囲選択の拡張を使わず、標準のListBoxと同じ動きになる
        public Boolean DragSelectEnabled { get; set; } = true;

        private Boolean _dragging;
        private Boolean _ctrl;
        private Boolean _moved;
        private int _anchor;
        private int _current;
        private readonly HashSet<int> _baseSelected = new HashSet<int>();
        private Timer _scrollTimer;

        protected override void WndProc(ref Message m)
        {
            if (DragSelectEnabled && SelectionMode == SelectionMode.MultiExtended)
            {
                switch (m.Msg)
                {
                    case WM_LBUTTONDOWN:
                        if (BeginDrag(LoWord(m.LParam), HiWord(m.LParam)))
                        {
                            return;
                        }
                        break;
                    case WM_MOUSEMOVE:
                        if (_dragging)
                        {
                            UpdateDrag(LoWord(m.LParam), HiWord(m.LParam));
                            return;
                        }
                        break;
                    case WM_LBUTTONUP:
                        if (_dragging)
                        {
                            EndDrag(LoWord(m.LParam), HiWord(m.LParam));
                            return;
                        }
                        break;
                    case WM_CAPTURECHANGED:
                        // 他のウィンドウにマウスを奪われたときは、そこで範囲選択を終える
                        if (_dragging)
                        {
                            StopDrag();
                        }
                        break;
                }
            }

            base.WndProc(ref m);
        }

        private static int LoWord(IntPtr lParam)
        {
            return (short)(lParam.ToInt64() & 0xFFFF);
        }

        private static int HiWord(IntPtr lParam)
        {
            return (short)((lParam.ToInt64() >> 16) & 0xFFFF);
        }

        // 左ボタンを押した。範囲選択を自前で始められたらtrue(falseなら標準の処理に任せる)
        private Boolean BeginDrag(int x, int y)
        {
            // Shift+クリックは標準の範囲選択に任せる
            if ((ModifierKeys & Keys.Shift) == Keys.Shift)
            {
                return false;
            }

            int index = IndexFromPoint(x, y);
            if (index == ListBox.NoMatches)
            {
                // 行の無い所のクリックも標準に任せる
                return false;
            }

            Focus();
            OnMouseDown(new MouseEventArgs(MouseButtons.Left, 1, x, y, 0));

            _ctrl = (ModifierKeys & Keys.Control) == Keys.Control;
            _baseSelected.Clear();
            BeginUpdate();
            try
            {
                if (_ctrl)
                {
                    foreach (int i in SelectedIndices)
                    {
                        _baseSelected.Add(i);
                    }
                }
                else
                {
                    ClearSelected();
                }
                SetSelected(index, true);
            }
            finally
            {
                EndUpdate();
            }

            _anchor = index;
            _current = index;
            _moved = false;
            _dragging = true;
            Capture = true;
            StartScrollTimer();
            SetAnchorAndCaret(index, index);
            return true;
        }

        // ドラッグ中にマウスが動いた(または自動スクロールのタイマーが来た)
        private void UpdateDrag(int x, int y)
        {
            int index = IndexFromDragPoint(y);
            if (index < 0 || index == _current)
            {
                return;
            }

            int oldCurrent = _current;
            _current = index;
            _moved = true;
            ApplyRange(oldCurrent, index);
            SetAnchorAndCaret(_anchor, index);
        }

        private void EndDrag(int x, int y)
        {
            // 最後の位置までを反映してから終える
            UpdateDrag(x, y);

            // Ctrl+クリックだけ(動かしていない)で、元から選ばれていた行なら選択を外す
            if (_ctrl && !_moved && _baseSelected.Contains(_anchor))
            {
                SetSelected(_anchor, false);
            }

            StopDrag();
            OnMouseUp(new MouseEventArgs(MouseButtons.Left, 1, x, y, 0));
        }

        private void StopDrag()
        {
            _dragging = false;
            _baseSelected.Clear();
            StopScrollTimer();
            if (Capture)
            {
                Capture = false;
            }
        }

        // 旧位置と新位置のあいだの行だけ、選択状態を「アンカー〜現在位置の範囲 または Ctrl前の選択」に合わせ直す
        private void ApplyRange(int oldCurrent, int newCurrent)
        {
            int rangeLow = Math.Min(_anchor, newCurrent);
            int rangeHigh = Math.Max(_anchor, newCurrent);
            int from = Math.Min(rangeLow, Math.Min(_anchor, oldCurrent));
            int to = Math.Max(rangeHigh, Math.Max(_anchor, oldCurrent));

            BeginUpdate();
            try
            {
                for (int i = from; i <= to && i < Items.Count; i++)
                {
                    Boolean want = (rangeLow <= i && i <= rangeHigh) || _baseSelected.Contains(i);
                    if (GetSelected(i) != want)
                    {
                        SetSelected(i, want);
                    }
                }
            }
            finally
            {
                EndUpdate();
            }
        }

        // ドラッグ中のマウスのY座標(クライアント座標)が指している行。リストの外なら端の行にそろえる
        private int IndexFromDragPoint(int y)
        {
            if (Items.Count == 0)
            {
                return -1;
            }
            if (y < 0)
            {
                return TopIndex;
            }

            int clampedY = Math.Min(y, ClientSize.Height - 1);
            int index = IndexFromPoint(1, clampedY);
            // 最後の行より下の空白(NoMatches)は、最後の行として扱う
            return index == ListBox.NoMatches ? Items.Count - 1 : index;
        }

        private void SetAnchorAndCaret(int anchor, int caret)
        {
            if (!IsHandleCreated)
            {
                return;
            }
            SendMessage(Handle, LB_SETANCHORINDEX, (IntPtr)anchor, IntPtr.Zero);
            SendMessage(Handle, LB_SETCARETINDEX, (IntPtr)caret, IntPtr.Zero);
        }

        private void StartScrollTimer()
        {
            if (_scrollTimer == null)
            {
                _scrollTimer = new Timer();
                _scrollTimer.Interval = ScrollIntervalMsec;
                _scrollTimer.Tick += ScrollTimer_Tick;
            }
            _scrollTimer.Start();
        }

        private void StopScrollTimer()
        {
            if (_scrollTimer != null)
            {
                _scrollTimer.Stop();
            }
        }

        // マウスがリストの上下の外にあるあいだ、スクロールしながら選択を広げ続ける
        // (外へ出すほど速い。マウスを止めていてもこのタイマーで進む)
        private void ScrollTimer_Tick(object sender, EventArgs e)
        {
            if (!_dragging)
            {
                StopScrollTimer();
                return;
            }

            Point p = PointToClient(Cursor.Position);
            int itemHeight = Math.Max(1, ItemHeight);
            if (p.Y < 0)
            {
                int step = Math.Min(MaxScrollStep, 1 + (-p.Y) / (itemHeight * 2));
                TopIndex = Math.Max(0, TopIndex - step);
            }
            else if (p.Y >= ClientSize.Height)
            {
                int step = Math.Min(MaxScrollStep, 1 + (p.Y - ClientSize.Height) / (itemHeight * 2));
                TopIndex = Math.Min(Items.Count - 1, TopIndex + step);
            }
            else
            {
                return;
            }

            UpdateDrag(p.X, p.Y);
        }

        protected override void Dispose(Boolean disposing)
        {
            if (disposing && _scrollTimer != null)
            {
                _scrollTimer.Dispose();
                _scrollTimer = null;
            }
            base.Dispose(disposing);
        }
    }
}
