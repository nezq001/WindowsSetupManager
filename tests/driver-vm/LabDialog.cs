using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

// The disposable VM can have the Start menu in front of the broker.
// Address only the controls of the exact process started by the test.
public static class LabDialog
{
    public sealed class Control
    {
        public IntPtr Handle;
        public string Text;
        public bool IsButton;
    }

    private delegate bool Visitor(IntPtr handle, IntPtr context);
    [DllImport("user32.dll")] private static extern bool EnumWindows(Visitor visit, IntPtr context);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr window, StringBuilder text, int size);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr window, Visitor visit, IntPtr context);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out int pid);
    [DllImport("user32.dll")] private static extern bool IsChild(IntPtr parent, IntPtr child);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr window);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)]
    private static extern int GetClassName(IntPtr window, StringBuilder name, int size);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr count,
        StringBuilder text, uint flags, uint milliseconds, out IntPtr result);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window, uint message, IntPtr w, IntPtr l);

    private static bool Owned(IntPtr window, int expected)
    {
        int pid;
        return GetWindowThreadProcessId(window, out pid)!=0 && pid==expected && IsWindowVisible(window);
    }

    public static IntPtr FindDialog(int pid)
    {
        return FindDialog(pid,null);
    }

    public static IntPtr FindDialog(int pid,string caption)
    {
        IntPtr dialog=IntPtr.Zero;
        EnumWindows(delegate(IntPtr window,IntPtr context) {
            if (!Owned(window,pid)) return true;
            var text=new StringBuilder(256);
            GetWindowText(window,text,text.Capacity);
            if (caption!=null ? text.ToString()==caption :
                (text.ToString()=="Winluma \u2022 Driver Center" ||
                text.ToString()=="Winquora \u2022 Driver Center" ||
                text.ToString()=="Winquora (Preview) \u2022 Driver Center")) {
                dialog=window;
                return false;
            }
            return true;
        },IntPtr.Zero);
        return dialog;
    }

    public static void Close(IntPtr window,int pid)
    {
        if(!Owned(window,pid) || !PostMessage(window,0x0010,IntPtr.Zero,IntPtr.Zero))
            throw new InvalidOperationException("Lab window unavailable.");
    }

    public static Control[] Children(IntPtr parent, int pid)
    {
        var controls=new List<Control>();
        if (!Owned(parent,pid)) return controls.ToArray();
        EnumChildWindows(parent,delegate(IntPtr window,IntPtr context) {
            if (!Owned(window,pid)) return true;
            var name=new StringBuilder(256);
            var text=new StringBuilder(32768);
            IntPtr result;
            GetClassName(window,name,name.Capacity);
            if (SendMessageTimeout(window,0x000D,(IntPtr)text.Capacity,text,2,2000,out result)!=IntPtr.Zero)
                controls.Add(new Control { Handle=window, Text=text.ToString(),
                    IsButton=name.ToString().IndexOf("BUTTON",StringComparison.OrdinalIgnoreCase)>=0 });
            return true;
        },IntPtr.Zero);
        return controls.ToArray();
    }

    public static void Click(IntPtr parent, IntPtr button, int pid)
    {
        if (!Owned(parent,pid) || !Owned(button,pid) || !IsChild(parent,button) ||
            !IsWindowEnabled(button) || !PostMessage(button,0x00F5,IntPtr.Zero,IntPtr.Zero))
            throw new InvalidOperationException("Broker confirmation is no longer available.");
    }
}
