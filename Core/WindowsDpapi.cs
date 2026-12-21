using System;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace RandomDrawer
{
    /// <summary>
    /// Windows 数据保护接口（CurrentUser 作用域）。用于把内容密钥绑定到当前 Windows 用户；
    /// 不包装签名私钥，因此本机免密读取不会获得写权限。
    /// </summary>
    internal static class WindowsDpapi
    {
        private const int CryptProtectUiForbidden = 0x1;

        [StructLayout(LayoutKind.Sequential)]
        private struct DataBlob
        {
            public int cbData;
            public IntPtr pbData;
        }

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CryptProtectData(
            ref DataBlob pDataIn,
            string? szDataDescr,
            IntPtr pOptionalEntropy,
            IntPtr pvReserved,
            IntPtr pPromptStruct,
            int dwFlags,
            out DataBlob pDataOut);

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CryptUnprotectData(
            ref DataBlob pDataIn,
            IntPtr ppszDataDescr,
            IntPtr pOptionalEntropy,
            IntPtr pvReserved,
            IntPtr pPromptStruct,
            int dwFlags,
            out DataBlob pDataOut);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr LocalFree(IntPtr hMem);

        public static bool TryProtect(byte[] plain, byte[]? entropy, out byte[] protectedBytes, out string detail)
        {
            protectedBytes = Array.Empty<byte>();
            detail = "";
            if (plain == null || plain.Length == 0)
            {
                detail = "待保护数据为空";
                return false;
            }

            if (!OperatingSystem.IsWindows())
            {
                detail = "当前系统不支持 Windows 数据保护";
                return false;
            }

            IntPtr inputPtr = IntPtr.Zero;
            IntPtr entropyPtr = IntPtr.Zero;
            IntPtr entropyBlobPtr = IntPtr.Zero;
            DataBlob output = default;
            try
            {
                inputPtr = AllocPinnedCopy(plain);
                if (entropy != null && entropy.Length > 0)
                {
                    entropyPtr = AllocPinnedCopy(entropy);
                    var entropyBlob = new DataBlob
                    {
                        cbData = entropy.Length,
                        pbData = entropyPtr
                    };
                    entropyBlobPtr = Marshal.AllocHGlobal(Marshal.SizeOf<DataBlob>());
                    Marshal.StructureToPtr(entropyBlob, entropyBlobPtr, false);
                }

                var input = new DataBlob
                {
                    cbData = plain.Length,
                    pbData = inputPtr
                };

                bool ok = CryptProtectData(
                    ref input, null, entropyBlobPtr, IntPtr.Zero, IntPtr.Zero,
                    CryptProtectUiForbidden, out output);

                if (!ok)
                {
                    int error = Marshal.GetLastWin32Error();
                    detail = "Windows 数据保护失败：" + new Win32Exception(error).Message;
                    return false;
                }

                if (output.cbData <= 0 || output.pbData == IntPtr.Zero)
                {
                    detail = "Windows 数据保护返回空数据";
                    return false;
                }

                byte[] result = new byte[output.cbData];
                Marshal.Copy(output.pbData, result, 0, output.cbData);
                protectedBytes = result;
                return true;
            }
            catch (Exception ex)
            {
                detail = "Windows 数据保护异常：" + ex.Message;
                return false;
            }
            finally
            {
                if (output.pbData != IntPtr.Zero)
                {
                    ZeroLocalAndFree(output.pbData, output.cbData);
                }
                if (inputPtr != IntPtr.Zero) ZeroAndFree(inputPtr, plain.Length);
                if (entropyPtr != IntPtr.Zero && entropy != null) ZeroAndFree(entropyPtr, entropy.Length);
                if (entropyBlobPtr != IntPtr.Zero) Marshal.FreeHGlobal(entropyBlobPtr);
            }
        }

        public static bool TryUnprotect(byte[] protectedBytes, byte[]? entropy, out byte[] plain, out string detail)
        {
            plain = Array.Empty<byte>();
            detail = "";
            if (protectedBytes == null || protectedBytes.Length == 0)
            {
                detail = "待解密数据为空";
                return false;
            }

            if (!OperatingSystem.IsWindows())
            {
                detail = "当前系统不支持 Windows 数据保护";
                return false;
            }

            IntPtr inputPtr = IntPtr.Zero;
            IntPtr entropyPtr = IntPtr.Zero;
            IntPtr entropyBlobPtr = IntPtr.Zero;
            DataBlob output = default;
            try
            {
                inputPtr = AllocPinnedCopy(protectedBytes);
                if (entropy != null && entropy.Length > 0)
                {
                    entropyPtr = AllocPinnedCopy(entropy);
                    var entropyBlob = new DataBlob
                    {
                        cbData = entropy.Length,
                        pbData = entropyPtr
                    };
                    entropyBlobPtr = Marshal.AllocHGlobal(Marshal.SizeOf<DataBlob>());
                    Marshal.StructureToPtr(entropyBlob, entropyBlobPtr, false);
                }

                var input = new DataBlob
                {
                    cbData = protectedBytes.Length,
                    pbData = inputPtr
                };

                bool ok = CryptUnprotectData(
                    ref input, IntPtr.Zero, entropyBlobPtr, IntPtr.Zero, IntPtr.Zero,
                    CryptProtectUiForbidden, out output);

                if (!ok)
                {
                    detail = "当前 Windows 用户无法解开本机内容密钥";
                    return false;
                }

                if (output.cbData <= 0 || output.pbData == IntPtr.Zero)
                {
                    detail = "Windows 数据保护返回空数据";
                    return false;
                }

                byte[] result = new byte[output.cbData];
                Marshal.Copy(output.pbData, result, 0, output.cbData);
                plain = result;
                return true;
            }
            catch (Exception ex)
            {
                detail = "Windows 数据保护异常：" + ex.Message;
                return false;
            }
            finally
            {
                if (output.pbData != IntPtr.Zero)
                {
                    ZeroLocalAndFree(output.pbData, output.cbData);
                }
                if (inputPtr != IntPtr.Zero) ZeroAndFree(inputPtr, protectedBytes.Length);
                if (entropyPtr != IntPtr.Zero && entropy != null) ZeroAndFree(entropyPtr, entropy.Length);
                if (entropyBlobPtr != IntPtr.Zero) Marshal.FreeHGlobal(entropyBlobPtr);
            }
        }

        private static IntPtr AllocPinnedCopy(byte[] bytes)
        {
            IntPtr ptr = Marshal.AllocHGlobal(bytes.Length);
            Marshal.Copy(bytes, 0, ptr, bytes.Length);
            return ptr;
        }

        private static void ZeroAndFree(IntPtr ptr, int length)
        {
            ZeroMemory(ptr, length);
            try { Marshal.FreeHGlobal(ptr); } catch { }
        }

        private static void ZeroLocalAndFree(IntPtr ptr, int length)
        {
            ZeroMemory(ptr, length);
            try { LocalFree(ptr); } catch { }
        }

        private static void ZeroMemory(IntPtr ptr, int length)
        {
            try
            {
                if (length <= 0) return;
                byte[] zeros = new byte[length];
                Marshal.Copy(zeros, 0, ptr, length);
            }
            catch { }
        }
    }
}
