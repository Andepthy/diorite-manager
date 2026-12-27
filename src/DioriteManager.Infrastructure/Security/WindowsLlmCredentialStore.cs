using System.ComponentModel;
using System.Runtime.InteropServices;
using DioriteManager.Application.Settings;

namespace DioriteManager.Infrastructure.Security;

/// <summary>
/// Stores each LLM profile's API key as a generic Windows Credential Manager entry for
/// the current user. Non-secret profile metadata remains in appsettings.json.
/// </summary>
public sealed class WindowsLlmCredentialStore : ILlmCredentialStore
{
    internal const string TargetPrefix = "DioriteManager/LlmTranslationProfile/";
    private const uint CredentialTypeGeneric = 1;
    private const uint CredentialPersistLocalMachine = 2;
    private const int ErrorNotFound = 1168;

    public Task<string?> GetApiKeyAsync(Guid profileId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Read(GetTargetName(profileId)));
    }

    public Task SaveApiKeyAsync(Guid profileId, string apiKey, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);
        var normalized = apiKey.Trim();
        if (normalized.Length > LlmProfileValidation.MaxApiKeyLength)
        {
            throw new ArgumentOutOfRangeException(
                nameof(apiKey),
                $"API Key 不能超过 {LlmProfileValidation.MaxApiKeyLength} 个字符。");
        }

        Write(GetTargetName(profileId), normalized);
        return Task.CompletedTask;
    }

    public Task DeleteApiKeyAsync(Guid profileId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Delete(GetTargetName(profileId));
        return Task.CompletedTask;
    }

    internal static string GetTargetName(Guid profileId) => TargetPrefix + profileId.ToString("N");

    private static void Write(string targetName, string apiKey)
    {
        var bytes = System.Text.Encoding.Unicode.GetBytes(apiKey);
        var blob = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, blob, bytes.Length);
            var credential = new NativeCredential
            {
                Type = CredentialTypeGeneric,
                TargetName = targetName,
                CredentialBlobSize = (uint)bytes.Length,
                CredentialBlob = blob,
                Persist = CredentialPersistLocalMachine,
                UserName = Environment.UserName
            };
            if (!NativeMethods.CredWrite(ref credential, 0))
            {
                throw new Win32Exception(
                    Marshal.GetLastWin32Error(),
                    "无法把 LLM API Key 写入 Windows 凭据管理器。");
            }
        }
        finally
        {
            Marshal.FreeHGlobal(blob);
        }
    }

    private static string? Read(string targetName)
    {
        if (!NativeMethods.CredRead(targetName, CredentialTypeGeneric, 0, out var credentialPointer))
        {
            var error = Marshal.GetLastWin32Error();
            if (error == ErrorNotFound)
            {
                return null;
            }

            throw new Win32Exception(error, "无法从 Windows 凭据管理器读取 LLM API Key。");
        }

        try
        {
            var credential = Marshal.PtrToStructure<NativeCredential>(credentialPointer);
            if (credential.CredentialBlobSize == 0 || credential.CredentialBlob == IntPtr.Zero)
            {
                return null;
            }

            var characterCount = checked((int)(credential.CredentialBlobSize / 2));
            return Marshal.PtrToStringUni(credential.CredentialBlob, characterCount);
        }
        finally
        {
            NativeMethods.CredFree(credentialPointer);
        }
    }

    private static void Delete(string targetName)
    {
        if (!NativeMethods.CredDelete(targetName, CredentialTypeGeneric, 0))
        {
            var error = Marshal.GetLastWin32Error();
            if (error != ErrorNotFound)
            {
                throw new Win32Exception(error, "无法从 Windows 凭据管理器删除 LLM API Key。");
            }
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NativeCredential
    {
        public uint Flags;
        public uint Type;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string TargetName;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? TargetAlias;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? UserName;
    }

    private static partial class NativeMethods
    {
        [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool CredWrite(ref NativeCredential credential, uint flags);

        [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool CredRead(
            string targetName,
            uint type,
            uint flags,
            out IntPtr credential);

        [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool CredDelete(string targetName, uint type, uint flags);

        [DllImport("advapi32.dll")]
        internal static extern void CredFree(IntPtr buffer);
    }
}
