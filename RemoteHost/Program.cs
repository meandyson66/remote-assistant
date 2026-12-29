namespace RemoteHost;

static class Program
{
    [STAThread]
    static void Main()
    {
        using var mutex = new Mutex(true, @"Local\RemoteHost.SingleInstance", out var created);
        if (!created)
        {
            MessageBox.Show("远程助手已经在运行。请查看任务栏中的窗口。", "远程助手",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }
}
