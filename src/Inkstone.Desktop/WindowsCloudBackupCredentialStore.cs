using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Inkstone.Core.Models;
using Inkstone.Core.Services;

namespace Inkstone.Desktop;

public sealed class WindowsCloudBackupCredentialStore : ICloudBackupCredentialStore
{
    private const int CredentialTypeGeneric = 1;
    private const int CredentialPersistLocalMachine = 2;
    private const int ErrorNotFound = 1168;
    private const int MaximumBlobSize = 2560;
    private const string TargetPrefix = "Inkstone.Cloud.";

    public Task<CloudBackupCredential?> ReadAsync(
        string providerId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var target = TargetName(providerId);
        if (!CredRead(target, CredentialTypeGeneric, 0, out var pointer))
        {
            var error = Marshal.GetLastWin32Error();
            if (error == ErrorNotFound) return Task.FromResult<CloudBackupCredential?>(null);
            throw new Win32Exception(error, "无法读取 Windows 凭据管理器中的网盘凭据。");
        }

        byte[]? bytes = null;
        try
        {
            var native = Marshal.PtrToStructure<NativeCredential>(pointer);
            if (native.CredentialBlob == IntPtr.Zero || native.CredentialBlobSize == 0)
                return Task.FromResult<CloudBackupCredential?>(null);
            bytes = new byte[native.CredentialBlobSize];
            Marshal.Copy(native.CredentialBlob, bytes, 0, bytes.Length);
            var payload = JsonSerializer.Deserialize<CredentialPayload>(bytes);
            if (payload is null) return Task.FromResult<CloudBackupCredential?>(null);
            return Task.FromResult<CloudBackupCredential?>(new CloudBackupCredential
            {
                RefreshToken = payload.RefreshToken ?? string.Empty,
                UserName = payload.UserName ?? string.Empty,
                Password = payload.Password ?? string.Empty,
                AccountLabel = payload.AccountLabel ?? string.Empty,
            });
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("Windows 凭据管理器中的网盘凭据已损坏。", error);
        }
        finally
        {
            if (bytes is not null) CryptographicOperations.ZeroMemory(bytes);
            CredFree(pointer);
        }
    }

    public Task WriteAsync(
        string providerId,
        CloudBackupCredential credential,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(credential);
        var normalizedProvider = NormalizeProviderId(providerId);
        var payload = normalizedProvider == CloudBackupProviderIds.OneDrive
            ? new CredentialPayload(credential.RefreshToken, string.Empty, string.Empty, credential.AccountLabel)
            : new CredentialPayload(string.Empty, credential.UserName, credential.Password, credential.AccountLabel);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload);
        if (bytes.Length > MaximumBlobSize)
        {
            CryptographicOperations.ZeroMemory(bytes);
            throw new InvalidOperationException("网盘凭据超过 Windows 凭据管理器允许的大小。");
        }

        var blob = Marshal.AllocCoTaskMem(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, blob, bytes.Length);
            var native = new NativeCredential
            {
                Type = CredentialTypeGeneric,
                TargetName = TargetPrefix + normalizedProvider,
                CredentialBlobSize = (uint)bytes.Length,
                CredentialBlob = blob,
                Persist = CredentialPersistLocalMachine,
                UserName = string.IsNullOrWhiteSpace(credential.AccountLabel)
                    ? Environment.UserName
                    : credential.AccountLabel,
            };
            if (!CredWrite(ref native, 0))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "无法将网盘凭据写入 Windows 凭据管理器。");
            return Task.CompletedTask;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
            for (var index = 0; index < bytes.Length; index++) Marshal.WriteByte(blob, index, 0);
            Marshal.FreeCoTaskMem(blob);
        }
    }

    public Task DeleteAsync(
        string providerId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!CredDelete(TargetName(providerId), CredentialTypeGeneric, 0))
        {
            var error = Marshal.GetLastWin32Error();
            if (error != ErrorNotFound)
                throw new Win32Exception(error, "无法删除 Windows 凭据管理器中的网盘凭据。");
        }
        return Task.CompletedTask;
    }

    private static string TargetName(string providerId) => TargetPrefix + NormalizeProviderId(providerId);

    private static string NormalizeProviderId(string providerId) => providerId?.Trim().ToLowerInvariant() switch
    {
        CloudBackupProviderIds.OneDrive => CloudBackupProviderIds.OneDrive,
        CloudBackupProviderIds.WebDav => CloudBackupProviderIds.WebDav,
        _ => throw new ArgumentException("不支持的网盘凭据类型。", nameof(providerId)),
    };

    private sealed record CredentialPayload(
        string? RefreshToken,
        string? UserName,
        string? Password,
        string? AccountLabel);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NativeCredential
    {
        public uint Flags;
        public uint Type;
        public string TargetName;
        public string? Comment;
        public FILETIME LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(string target, int type, int flags, out IntPtr credentialPointer);

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWrite(ref NativeCredential credential, uint flags);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDelete(string target, int type, int flags);

    [DllImport("advapi32.dll")]
    private static extern void CredFree(IntPtr buffer);
}
