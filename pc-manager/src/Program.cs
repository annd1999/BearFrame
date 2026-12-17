using System;
using System.Reflection;
using System.Windows.Forms;

[assembly: AssemblyTitle("小熊画集")]
[assembly: AssemblyProduct("小熊画集")]
[assembly: AssemblyCompany("DougLong")]
[assembly: AssemblyVersion("1.0.0.0")]

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Length == 3 && args[0] == "--apply-update") {
            AppUpdate.Apply(args[1], args[2]);
            return;
        }
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new MainForm());
    }
}
