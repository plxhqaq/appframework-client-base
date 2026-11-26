using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
// 本控件的聚合值依赖属性名为 Key（string），会遮蔽 System.Windows.Input.Key 枚举，此处以别名引用按键枚举。
using InputKey = System.Windows.Input.Key;

namespace AppFramework.UI.Controls
{
    /// <summary>
    /// 6 位分格密钥输入控件（纯表现层，无业务/网络逻辑）：
    /// 每框仅 1 位数字、填满自动前进、退格回退、屏蔽粘贴、聚焦即全选；凑满 6 位触发 <see cref="Completed"/>。
    /// 对外聚合值由 <see cref="Key"/> 依赖属性承载（与宿主 VM 双向绑定；VM 推入空串即整盘清空）。
    /// </summary>
    public partial class SixDigitKeyInput : UserControl
    {
        private readonly TextBox[] _boxes;
        private bool _suppress;

        public SixDigitKeyInput()
        {
            InitializeComponent();
            _boxes = [Box0, Box1, Box2, Box3, Box4, Box5];

            for (int i = 0; i < _boxes.Length; i++)
            {
                TextBox box = _boxes[i];
                int index = i;

                // 仅允许数字输入（IME/粘贴以外的直接输入也拦下非数字）
                box.PreviewTextInput += (_, e) => e.Handled = !IsDigit(e.Text);
                box.TextChanged += (_, _) => OnBoxTextChanged(index);
                box.PreviewKeyDown += (_, e) => OnBoxPreviewKeyDown(index, e);
                box.GotKeyboardFocus += (_, _) => box.SelectAll();
                // 屏蔽粘贴：清空整盘让用户逐位输入（不支持一次性粘贴 6 位）
                DataObject.AddPastingHandler(box, OnPasteBlocked);
            }
        }

        #region Key 依赖属性

        public static readonly DependencyProperty KeyProperty = DependencyProperty.Register(
            "Key", typeof(string), typeof(SixDigitKeyInput),
            new FrameworkPropertyMetadata(string.Empty,
                FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnKeyChanged));

        /// <summary>聚合后的密钥（当前已输入字符按框序拼接，通常 0..6 位）。</summary>
        public string Key
        {
            get { return (string)GetValue(KeyProperty); }
            set { SetValue(KeyProperty, value); }
        }

        private static void OnKeyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var control = (SixDigitKeyInput)d;
            if (control._suppress)
            {
                return;
            }

            control.Distribute((string)e.NewValue);
        }

        #endregion

        /// <summary>凑满 6 位时触发（宿主可借此直接提交）。</summary>
        public event EventHandler? Completed;

        /// <summary>清空全部输入框并把焦点放回首框。</summary>
        public void Clear()
        {
            SetKeySilently(string.Empty);
            Distribute(string.Empty);
            FocusIndex(0);
        }

        private void OnBoxTextChanged(int index)
        {
            if (_suppress)
            {
                return;
            }

            TextBox box = _boxes[index];
            // 只保留数字（防御非数字写入，如某些输入法候选）
            string filtered = FilterDigits(box.Text);
            if (filtered != box.Text)
            {
                SetBoxText(box, filtered);
            }

            if (filtered.Length == 1 && index < _boxes.Length - 1)
            {
                FocusIndex(index + 1);
            }

            string assembled = Assemble();
            SetKeySilently(assembled);

            if (assembled.Length == _boxes.Length)
            {
                Completed?.Invoke(this, EventArgs.Empty);
            }
        }

        private void OnBoxPreviewKeyDown(int index, KeyEventArgs e)
        {
            TextBox box = _boxes[index];

            switch (e.Key)
            {
                case InputKey.Back:
                    // 当前框有内容：交给默认行为删除；已空：回退上一框并清空之
                    if (box.Text.Length == 0 && index > 0)
                    {
                        SetBoxText(_boxes[index - 1], string.Empty);
                        FocusIndex(index - 1);
                        e.Handled = true;
                    }
                    break;

                case InputKey.Delete:
                    if (box.Text.Length == 0 && index < _boxes.Length - 1)
                    {
                        SetBoxText(_boxes[index + 1], string.Empty);
                        FocusIndex(index + 1);
                        e.Handled = true;
                    }
                    break;

                case InputKey.Left:
                    if (index > 0)
                    {
                        FocusIndex(index - 1);
                        e.Handled = true;
                    }
                    break;

                case InputKey.Right:
                    if (index < _boxes.Length - 1)
                    {
                        FocusIndex(index + 1);
                        e.Handled = true;
                    }
                    break;

                case InputKey.Space:
                    e.Handled = true;
                    break;
            }
        }

        private void OnPasteBlocked(object sender, DataObjectPastingEventArgs e)
        {
            // 不支持粘贴：直接取消，保持"逐位输入"约束
            e.CancelCommand();
        }

        private void Distribute(string? value)
        {
            string digits = FilterDigits(value ?? string.Empty);
            for (int i = 0; i < _boxes.Length; i++)
            {
                SetBoxText(_boxes[i], i < digits.Length ? digits[i].ToString() : string.Empty);
            }
        }

        private string Assemble()
        {
            var chars = new char[_boxes.Length];
            int len = 0;
            foreach (TextBox box in _boxes)
            {
                if (box.Text.Length > 0)
                {
                    chars[len++] = box.Text[0];
                }
            }
            return new string(chars, 0, len);
        }

        private void SetKeySilently(string value)
        {
            _suppress = true;
            Key = value;
            _suppress = false;
        }

        private static void SetBoxText(TextBox box, string text)
        {
            if (box.Text != text)
            {
                box.Text = text;
            }
        }

        private void FocusIndex(int index)
        {
            TextBox box = _boxes[index];
            box.Focus();
            box.SelectAll();
        }

        private static bool IsDigit(string text) =>
            text.Length == 1 && text[0] >= '0' && text[0] <= '9';

        private static string FilterDigits(string text)
        {
            var sb = new System.Text.StringBuilder(text.Length);
            foreach (char c in text)
            {
                if (c >= '0' && c <= '9')
                {
                    sb.Append(c);
                }
            }
            return sb.ToString();
        }
    }
}
