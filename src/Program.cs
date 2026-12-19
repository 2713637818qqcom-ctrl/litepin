using System;
using System.Threading;
using System.Windows.Forms;

namespace LitePin
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            NativeMethods.EnableDpiAwareness();

            bool createdNew;
            using (Mutex mutex = new Mutex(true, "LitePin_SingleInstance_Mutex_v1", out createdNew))
            {
                if (!createdNew)
                {
                    MessageBox.Show("LitePin 已在系统托盘中运行。", "LitePin",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                AppDomain.CurrentDomain.ProcessExit += (s, e) => LivePinWindowForm.RestoreAllReparentedWindows();
                Application.ApplicationExit += (s, e) => LivePinWindowForm.RestoreAllReparentedWindows();
                Application.Run(new TrayAppContext());
            }
        }
    }
}
