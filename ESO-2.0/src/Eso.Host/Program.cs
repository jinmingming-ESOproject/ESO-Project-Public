using System.Diagnostics;
using Eso.Core.Protocol;

namespace Eso.Host;

public static class Program
{
    public static int Main(string[] args)
    {
        if (args.Contains("--eso-host"))
        {
            try
            {
                return HostServer.RunAsync(args).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("ESO host fatal: " + ex);
                return 1;
            }
        }

        Console.WriteLine("ESO Host " + HostServer.Version);
        Console.WriteLine("这是 ESO 容器的一部分，请使用 ESO Studio 打开对应的 .eso 文件。");
        Console.WriteLine("直接运行时需要 --eso-host 参数，该参数由 ESO Studio 自动传入。");
        return 0;
    }
}
