namespace BtJoin;

internal static class Program
{
    private static int Main(string[] args)
    {
        try
        {
            WinRtPairing.RunAsync(args).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            Environment.ExitCode = 1;
        }
        return Environment.ExitCode;
    }
}
