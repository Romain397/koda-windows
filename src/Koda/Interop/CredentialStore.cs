using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Koda.Core;

namespace Koda.Interop;

/// <summary>
/// A secret kept in the Windows Credential Manager, as a generic credential for this user on
/// this machine (CRED_PERSIST_LOCAL_MACHINE): never roamed, never in Koda's data folder, so a
/// copied data folder or library backup never carries an account with it.
///
/// One credential holds at most 2.5 KB, and a YouTube Music sign-in's cookie jar can be larger.
/// A value that doesn't fit is split across numbered credentials, and the target keeps a short
/// manifest naming how many; small values (Last.fm's key) stay one credential, as before.
/// </summary>
internal sealed class CredentialStore(string name) : ISecretStore
{
    private readonly string target = Program.IsPreview ? "Preview/" + name : name;
    private const int GenericType = 1;
    private const int PersistLocalMachine = 2;
    private const int NotFound = 1168;

    /// <summary>What one credential may hold, with room under the API's 2560-byte blob limit.</summary>
    private const int ChunkBytes = 2000;

    private const string LegacyChunkPrefix = "koda-chunks:1:";
    private const string ChunkPrefix = "koda-chunks:2:";
    private const int MaxChunks = 64;

    /// <summary>Rotations from requests in flight together all write the same target; the
    /// manifest and its chunks must change as one.</summary>
    private static readonly object Gate = new();

    public string? Read()
    {
        lock (Gate) return ReadLocked();
    }

    private string? ReadLocked()
    {
        var value = ReadRaw(target);
        if (value is null) return null;
        if (!TryReadManifest(value, out var slot, out var count))
        {
            return value.StartsWith(LegacyChunkPrefix, StringComparison.Ordinal)
                || value.StartsWith(ChunkPrefix, StringComparison.Ordinal) ? null : value;
        }

        var parts = new string[count];
        for (var index = 0; index < count; index++)
        {
            if (ReadRaw(ChunkTarget(slot, index)) is not { } part)
            {
                return null;
            }
            parts[index] = part;
        }
        return string.Concat(parts);
    }

    public void Write(string? value)
    {
        lock (Gate) WriteLocked(value);
    }

    private void WriteLocked(string? value)
    {
        var hasPrevious = TryReadManifest(ReadRaw(target), out var previousSlot, out var previousCount);
        if (value is null)
        {
            DeleteRaw(target);
            CleanChunks('a', MaxChunks);
            CleanChunks('b', MaxChunks);
            CleanChunks('\0', MaxChunks);
            return;
        }

        var chunks = Split(value);
        if (chunks.Count > MaxChunks)
        {
            throw new InvalidOperationException("The sign-in is too large to keep.");
        }

        if (chunks.Count == 1)
        {
            WriteRaw(target, value);
        }
        else
        {
            // Write to the unused slot, then commit the new version with one credential write.
            var slot = previousSlot == 'a' ? 'b' : 'a';
            try
            {
                for (var index = 0; index < chunks.Count; index++)
                {
                    WriteRaw(ChunkTarget(slot, index), chunks[index]);
                }
                WriteRaw(target, $"{ChunkPrefix}{slot}:{chunks.Count}");
            }
            catch
            {
                CleanChunks(slot, chunks.Count);
                throw;
            }
        }

        if (hasPrevious) CleanChunks(previousSlot, previousCount);
    }

    private static bool TryReadManifest(string? value, out char slot, out int count)
    {
        slot = '\0';
        count = 0;
        if (value?.StartsWith(LegacyChunkPrefix, StringComparison.Ordinal) == true)
        {
            return int.TryParse(value.AsSpan(LegacyChunkPrefix.Length), out count) && count is >= 1 and <= MaxChunks;
        }
        if (value?.StartsWith(ChunkPrefix, StringComparison.Ordinal) != true) return false;

        var manifest = value.AsSpan(ChunkPrefix.Length);
        if (manifest.Length < 3 || manifest[0] is not ('a' or 'b') || manifest[1] != ':') return false;
        if (!int.TryParse(manifest[2..], out count) || count is < 1 or > MaxChunks) return false;
        slot = manifest[0];
        return true;
    }

    private void CleanChunks(char slot, int count)
    {
        for (var index = 0; index < count; index++)
        {
            try
            {
                DeleteRaw(ChunkTarget(slot, index));
            }
            catch (InvalidOperationException)
            {
                // The active credential no longer points at this slot.
            }
        }
    }

    /// <summary>The value cut into pieces that each fit a credential, never splitting a
    /// character's UTF-8 bytes.</summary>
    private static List<string> Split(string value)
    {
        var chunks = new List<string>();
        if (value.Length == 0)
        {
            chunks.Add(value);
            return chunks;
        }

        var start = 0;
        while (start < value.Length)
        {
            var length = Math.Min(ChunkBytes, value.Length - start);
            while (length > 0 && Encoding.UTF8.GetByteCount(value.AsSpan(start, length)) > ChunkBytes)
            {
                length--;
            }
            if (length > 0 && char.IsHighSurrogate(value[start + length - 1]))
            {
                length--;
            }
            if (length == 0)
            {
                length = 1;
            }
            chunks.Add(value.Substring(start, length));
            start += length;
        }
        return chunks;
    }

    private string ChunkTarget(char slot, int index) => slot == '\0' ? $"{target}#{index}" : $"{target}#{slot}{index}";

    private static string? ReadRaw(string name)
    {
        if (!CredRead(name, GenericType, 0, out var pointer))
        {
            var error = Marshal.GetLastWin32Error();
            if (error == NotFound) return null;
            throw new InvalidOperationException("Windows couldn't read the saved credential.", new Win32Exception(error));
        }

        try
        {
            var credential = Marshal.PtrToStructure<Credential>(pointer);
            if (credential.CredentialBlob == IntPtr.Zero || credential.CredentialBlobSize == 0)
            {
                return null;
            }

            var bytes = new byte[credential.CredentialBlobSize];
            try
            {
                Marshal.Copy(credential.CredentialBlob, bytes, 0, bytes.Length);
                return Encoding.UTF8.GetString(bytes);
            }
            finally
            {
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(bytes);
            }
        }
        finally
        {
            CredFree(pointer);
        }
    }

    private static void WriteRaw(string name, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        var blob = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, blob, bytes.Length);
            var credential = new Credential
            {
                Type = GenericType,
                TargetName = name,
                CredentialBlobSize = bytes.Length,
                CredentialBlob = blob,
                Persist = PersistLocalMachine,
                UserName = Environment.UserName,
            };
            if (!CredWrite(ref credential, 0))
            {
                throw new InvalidOperationException("Windows couldn't save the credential.", new Win32Exception(Marshal.GetLastWin32Error()));
            }
        }
        finally
        {
            // The blob held the session: it is wiped before it is freed.
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(bytes);
            Marshal.Copy(bytes, 0, blob, bytes.Length);
            Marshal.FreeHGlobal(blob);
        }
    }

    private static void DeleteRaw(string name)
    {
        if (CredDelete(name, GenericType, 0)) return;
        var error = Marshal.GetLastWin32Error();
        if (error == NotFound) return;
        throw new InvalidOperationException("Windows couldn't remove the saved credential.", new Win32Exception(error));
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public int Flags;
        public int Type;
        public string TargetName;
        public string? Comment;
        public long LastWritten;
        public int CredentialBlobSize;
        public IntPtr CredentialBlob;
        public int Persist;
        public int AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string? UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(string target, int type, int flags, out IntPtr credential);

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWrite(ref Credential credential, int flags);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDelete(string target, int type, int flags);

    [DllImport("advapi32.dll")]
    private static extern void CredFree(IntPtr buffer);
}
