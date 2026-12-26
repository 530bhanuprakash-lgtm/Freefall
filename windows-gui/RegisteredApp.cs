using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace FreefallGui
{
    // Only complete, single-app requests. No task text ever reaches the shell.
    internal static class RegisteredApp
    {
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);

        [DllImport("user32.dll",CharSet=CharSet.Unicode)]
        static extern IntPtr FindWindowEx(IntPtr parent,IntPtr previous,string className,string title);

        public static string Match(string task)
        {
            Match m=Regex.Match(task.Trim(), @"^(?:please )?(?:open|start|launch) (?:the )?(notepad|calculator|(?:google )?chrome|whatsapp)(?: app)?[.!?]?$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            return m.Groups[1].Value.ToLowerInvariant().Replace("google ","");
        }

        public static async Task<bool> Launch(string app)
        {
            string id;
            switch(app)
            {
                case "whatsapp": id="5319275A.WhatsAppDesktop_cv1g1gvanyjgm!App"; break;
                case "notepad": id="Microsoft.WindowsNotepad_8wekyb3d8bbwe!App"; break;
                case "calculator": id="Microsoft.WindowsCalculator_8wekyb3d8bbwe!App"; break;
                case "chrome": id="Chrome"; break;
                default: throw new ArgumentException("Unknown application");
            }
            using(Process.Start(new ProcessStartInfo(
                System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe"),
                @"shell:AppsFolder\"+id){UseShellExecute=false})) {}
            for(int i=0;i<40;i++)
            {
                await Task.Delay(200);
                uint pid;
                IntPtr window=GetForegroundWindow();
                if(window==IntPtr.Zero) continue;
                if(app=="calculator")
                {
                    IntPtr child=FindWindowEx(window,IntPtr.Zero,"Windows.UI.Core.CoreWindow",null);
                    if(child!=IntPtr.Zero) window=child;
                }
                GetWindowThreadProcessId(window,out pid);
                try
                {
                    using(var process=Process.GetProcessById((int)pid))
                    {
                        string name=process.ProcessName.ToLowerInvariant();
                        if(name==app || (app=="calculator" && name=="calculatorapp") ||
                           (app=="whatsapp" && name=="whatsapp.root")) return true;
                    }
                }
                catch(ArgumentException) {}
                catch(InvalidOperationException) {}
            }
            return false;
        }
    }
}
