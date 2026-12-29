namespace VishasController.UI;

/// <summary>
/// 항상 반자로 입력되는 글자 입력칸(명세 03 §1.7). WinForms는 입력기의 마지막 상태를 앱 전체에 하나로 기억해
/// 입력칸을 옮길 때마다 다시 넣으므로, 한 번 전자가 되면 이 앱에서만 계속 전자로 남는다.
/// </summary>
sealed class HalfWidthTextBox : TextBox
{
    const int WM_SETFOCUS = 0x0007;
    const int WM_IME_NOTIFY = 0x0282;
    const int IMN_SETCONVERSIONMODE = 0x0006;
    const int IMN_SETOPENSTATUS = 0x0008;

    bool _pending;

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg == WM_SETFOCUS
            || (m.Msg == WM_IME_NOTIFY && (int)m.WParam is IMN_SETCONVERSIONMODE or IMN_SETOPENSTATUS))
            CheckLater();
    }

    // 입력기가 상태를 바꾸는 도중에 다시 바꾸지 않도록, 지금 메시지가 끝난 뒤에 본다
    void CheckLater()
    {
        if (_pending || !IsHandleCreated) return;
        _pending = true;
        BeginInvoke(() =>
        {
            _pending = false;
            if (Focused) ToHalfWidth();
        });
    }

    // 한글/영문은 그대로 두고 전자만 반자로 바꾼다. 바뀐 상태는 WinForms가 기억해 다른 입력칸에도 쓴다
    void ToHalfWidth()
    {
        switch (ImeContext.GetImeMode(Handle))
        {
            case ImeMode.HangulFull: ImeContext.SetImeStatus(ImeMode.Hangul, Handle); break;
            case ImeMode.AlphaFull: ImeContext.SetImeStatus(ImeMode.Alpha, Handle); break;
        }
    }
}
