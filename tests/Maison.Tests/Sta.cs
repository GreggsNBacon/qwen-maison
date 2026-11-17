namespace Maison.Tests;

/// <summary>Runs WPF imaging code on a single-threaded-apartment thread, as WPF requires.</summary>
internal static class Sta
{
    public static void Run(Action action)
    {
        Exception? error = null;
        var t = new Thread(() => { try { action(); } catch (Exception ex) { error = ex; } });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (error is not null) throw new InvalidOperationException("STA thread failed: " + error.Message, error);
    }
}
