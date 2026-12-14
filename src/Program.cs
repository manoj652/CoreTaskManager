using System;
using System.Windows.Forms;

namespace CoreTaskManager
{
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            string select = null;
            for (int i = 0; i < args.Length - 1; i++)
                if (args[i] == "--select") select = args[i + 1];
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm(select));
        }
    }
}
