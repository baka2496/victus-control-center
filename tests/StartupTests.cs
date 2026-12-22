using System;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using VictusQuiet;

// The guard handed the fans back 151 times in 52 hours after an automatic start (2026-12-20 to 12-23), because
// Windows starts scheduled tasks at low priority. These tests keep the start-up settings right.
// Nothing is registered with Windows and no fan is touched.
static class StartupTests
{
    [DllImport("kernel32.dll")] static extern bool GetProcessInformation(IntPtr process, int kind, out uint value, int size);
    [DllImport("ntdll.dll")] static extern int NtQueryInformationProcess(IntPtr process, int kind, out uint value, int size, IntPtr used);
    [DllImport("ntdll.dll")] static extern int NtSetInformationProcess(IntPtr process, int kind, ref uint value, int size);

    // What Windows really stored for the user's task: the bad defaults are partly not even written down.
    const string OldTask = "<Task version=\"1.2\"><Settings><DisallowStartIfOnBatteries>true</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>true</StopIfGoingOnBatteries></Settings>"
        + "<Actions><Exec><Command>\"C:\\Tools &amp; More's\\VictusControlPanel.exe\"</Command><Arguments>--tray</Arguments></Exec></Actions></Task>";

    static object Call(object target, string name, BindingFlags kind, params object[] args) { return target.GetType().InvokeMember(name, kind, null, target, args); }

    static int Main()
    {
        try
        {
            IntPtr self = Process.GetCurrentProcess().Handle; uint low = 0, memory, disk;
            Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal; NtSetInformationProcess(self, 33, ref low, 4);
            SteadyPriority.Apply();
            Process now = Process.GetCurrentProcess(); GetProcessInformation(self, 0, out memory, 4); NtQueryInformationProcess(self, 33, out disk, 4, IntPtr.Zero);
            if (now.PriorityClass != ProcessPriorityClass.AboveNormal || memory != 5 || disk != 2)
                throw new Exception("A low-priority start must be undone (processor " + now.PriorityClass + ", memory " + memory + ", disk " + disk + ")");
            Console.WriteLine("PASS: a low-priority start is undone for processor, memory and disk");

            const string exe = @"C:\Tools & More's\VictusControlPanel.exe";
            string mine = System.Security.Principal.WindowsIdentity.GetCurrent().User.Value, xml = AutoStartTask.Definition(exe, mine);
            if (!AutoStartTask.NeedsRepair(OldTask, exe)) throw new Exception("The old auto-start task must be repaired");
            if (AutoStartTask.NeedsRepair(OldTask, @"C:\Other\VictusControlPanel.exe") || AutoStartTask.NeedsRepair("", exe)) throw new Exception("Another copy's task, or no task, must be left alone");

            // Let Windows itself read the definition and write it back, without saving a task.
            object service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service"));
            Call(service, "Connect", BindingFlags.InvokeMethod, null, null, null, null);
            object task = Call(service, "NewTask", BindingFlags.InvokeMethod, 0);
            Call(task, "XmlText", BindingFlags.SetProperty, xml);
            string back = (string)Call(task, "XmlText", BindingFlags.GetProperty); object settings = Call(task, "Settings", BindingFlags.GetProperty);
            if (AutoStartTask.NeedsRepair(back, exe)) throw new Exception("A repaired task must not be repaired again: " + back);
            if ((int)Call(settings, "Priority", BindingFlags.GetProperty) != 4 || (string)Call(settings, "ExecutionTimeLimit", BindingFlags.GetProperty) != "PT0S"
                || (bool)Call(settings, "StopIfGoingOnBatteries", BindingFlags.GetProperty) || (bool)Call(settings, "DisallowStartIfOnBatteries", BindingFlags.GetProperty))
                throw new Exception("Windows understood the task settings differently: " + back);
            Console.WriteLine("PASS: the auto-start task has normal priority, no 72 hour limit and keeps running on battery; old tasks are repaired once");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
