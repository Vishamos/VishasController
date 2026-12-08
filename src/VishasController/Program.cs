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
        Application.Run(new TrayContext());
    }
}
