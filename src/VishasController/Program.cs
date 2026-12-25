using VishasController.Mcp;

namespace VishasController;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        bool updated = args.Contains(SelfUpdate.UpdatedArg);

        // 트레이 아이콘이 두 개 생기지 않도록 한 번만 실행
        using var mutex = new Mutex(true, @"Local\VishasController", out bool first);
        if (!first && updated)
        {
            // 새 버전으로 교체하는 중이면 앞 앱이 끝나기를 기다린다
            try { first = mutex.WaitOne(TimeSpan.FromSeconds(10)); }
            catch (AbandonedMutexException) { first = true; /* 앞 앱이 끝나며 놓은 것 */ }
        }
        if (!first)
        {
            MessageBox.Show("VishasController가 이미 실행 중입니다. 작업 표시줄 오른쪽 트레이를 확인하세요.",
                "VishasController", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        if (SelfUpdate.HandOver(updated)) return;

        ApplicationConfiguration.Initialize();
        LogUnhandledExceptions();
        FileLog.Write(Module.App, $"앱 켜짐 (버전 {PresetTools.ControllerVersion})");
        Application.Run(new TrayContext());
        FileLog.Write(Module.App, "앱 종료");
    }

    /// <summary>처리되지 않은 예외를 확인용 로그에 남긴다. 오류 창·종료 동작은 바꾸지 않는다(명세 03 §4.1h)</summary>
    static void LogUnhandledExceptions()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => FileLog.Crash(e.ExceptionObject as Exception, "종료되는 스레드");
        // 처리기를 달면 WinForms 기본 오류 창이 뜨지 않으므로 같은 창을 띄우고, "종료"를 누르면 기본처럼 끝낸다
        Application.ThreadException += (_, e) =>
        {
            FileLog.Crash(e.Exception, "UI 스레드");
            using var dialog = new ThreadExceptionDialog(e.Exception);
            if (dialog.ShowDialog() != DialogResult.Abort) return;
            Application.Exit();
            Environment.Exit(0);
        };
    }
}
