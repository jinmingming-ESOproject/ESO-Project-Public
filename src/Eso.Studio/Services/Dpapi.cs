using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Eso.Studio.Services;

/// <summary>
/// 最小 DPAPI 包装：只用于保护“重启后自动挂载”的 DEK。
/// 保护范围为 CurrentUser；登录任务以同一用户运行，因此可以解保护。
/// 这不是“安全存储”：同一用户/同一进程仍可调用 DPAPI 解开，只避免把明文
/// DEK 直接写进 JSON。
/// </summary>
internal static class Dpapi
{
    private const uint CryptProtectUiForbidden = 0x1;
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("ESO Studio Persistent Mount v1");

    private struct DataBlob
    {
        public int Size;
        public IntPtr Data;
    }

    public static string Protect(byte[] data)
    {
        return Convert.ToBase64String(Transform(data, protect: true));
    }

    public static byte[] Unprotect(string base64)
    {
        byte[] blob;
        try
        {
            blob = Convert.FromBase64String(base64);
        }
        catch (FormatException ex)
        {
            throw new InvalidDataException("持久化 DEK 不是有效的 Base64。", ex);
        }
        return Transform(blob, protect: false);
    }

    private static byte[] Transform(byte[] data, bool protect)
    {
        if (data.Length == 0)
            throw new ArgumentException("DPAPI 输入不能为空。", nameof(data));

        IntPtr inputData = Marshal.AllocHGlobal(data.Length);
        IntPtr entropyData = Marshal.AllocHGlobal(Entropy.Length);
        IntPtr entropyBlob = Marshal.AllocHGlobal(Marshal.SizeOf<DataBlob>());
        var output = new DataBlob();
        try
        {
            Marshal.Copy(data, 0, inputData, data.Length);
            Marshal.Copy(Entropy, 0, entropyData, Entropy.Length);

            var input = new DataBlob { Size = data.Length, Data = inputData };
            var entropy = new DataBlob { Size = Entropy.Length, Data = entropyData };
            Marshal.StructureToPtr(entropy, entropyBlob, false);

            bool ok = protect
                ? CryptProtectData(
                    ref input,
                    "ESO Studio persistent mount DEK",
                    entropyBlob,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    CryptProtectUiForbidden,
                    ref output)
                : CryptUnprotectData(
                    ref input,
                    IntPtr.Zero,
                    entropyBlob,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    CryptProtectUiForbidden,
                    ref output);
            if (!ok)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "DPAPI 调用失败。");

            if (output.Data == IntPtr.Zero || output.Size <= 0)
                throw new InvalidDataException("DPAPI 返回了空数据。");

            byte[] result = new byte[output.Size];
            Marshal.Copy(output.Data, result, 0, output.Size);
            return result;
        }
        finally
        {
            Marshal.FreeHGlobal(inputData);
            Marshal.FreeHGlobal(entropyData);
            Marshal.FreeHGlobal(entropyBlob);
            if (output.Data != IntPtr.Zero)
                LocalFree(output.Data);
        }
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(
        ref DataBlob dataIn,
        string? description,
        IntPtr optionalEntropy,
        IntPtr reserved,
        IntPtr promptStruct,
        uint flags,
        ref DataBlob dataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(
        ref DataBlob dataIn,
        IntPtr description,
        IntPtr optionalEntropy,
        IntPtr reserved,
        IntPtr promptStruct,
        uint flags,
        ref DataBlob dataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr memory);
}
