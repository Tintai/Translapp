using Avalonia;
using System;
using System.Threading.Tasks;

namespace Translapp;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // Globalne przechwytywanie wyjątków: bez tego crash zamyka program bez śladu
        // i nie da się ustalić, która linia zawiodła. Zapisujemy do crash.log obok danych.
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Translapp.Core.CrashLog.Write("AppDomain", e.ExceptionObject as Exception);

        TaskScheduler.UnobservedTaskException += (_, e) =>
            Translapp.Core.CrashLog.Write("Task", e.Exception);

        // Tryb diagnostyczny: nie buduje okna, tylko sprawdza warstwy i zapisuje raport.
        // Musi być PRZED AppBuilder — inaczej Avalonia wymaga X11 i wywala się na serwerze.
        if (args.Length > 0 && args[0].Equals("--selftest", StringComparison.OrdinalIgnoreCase))
        {
            var path = args.Length > 1 ? args[1] : "translapp-selftest.txt";
            Environment.Exit(SelfTest.Run(path) ? 0 : 1);
            return;
        }

        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace()
            .StartWithClassicDesktopLifetime(args);
    }
}
