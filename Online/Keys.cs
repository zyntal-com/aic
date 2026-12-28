using System.Runtime.InteropServices;
using System.Text;

namespace AiCoding.Online;

/// <summary>
/// The keys for the online services. They are in the Credential Manager of Windows, which keeps them encrypted for this user,
/// and never in a file of aic.
/// </summary>
static partial class Keys
{
    /// <summary>Another place for the tests, which must not touch the keys of the user.</summary>
    internal static string Prefix { get; set; } = "aic:";

    public static string? Read(string name)
    {
        if (!CredRead(Prefix + name, Generic, 0, out var found)) return null;
        try
        {
            var credential = Marshal.PtrToStructure<Credential>(found);
            if (credential.Size == 0) return null;
            var bytes = new byte[credential.Size];
            Marshal.Copy(credential.Blob, bytes, 0, bytes.Length);
            return Encoding.UTF8.GetString(bytes);
        }
        finally { CredFree(found); }
    }

    /// <summary>Windows keeps at most 2560 bytes under one name, so a longer secret goes in parts.</summary>
    const int Most = 2400;

    public static void Write(string name, string secret)
    {
        var bytes = Encoding.UTF8.GetBytes(secret);
        if (bytes.Length > Most) throw new ArgumentException("This is too long for a key.");
        var blob = Marshal.AllocHGlobal(Math.Max(1, bytes.Length));
        var (target, user) = (Marshal.StringToHGlobalUni(Prefix + name), Marshal.StringToHGlobalUni("aic"));
        try
        {
            Marshal.Copy(bytes, 0, blob, bytes.Length);
            var credential = new Credential { Type = Generic, Target = target, UserName = user, Blob = blob, Size = bytes.Length, Persist = 2 };   // on this PC only
            if (!CredWrite(ref credential, 0)) throw new InvalidOperationException($"Windows did not keep the key (error {Marshal.GetLastPInvokeError()}).");
        }
        finally
        {
            Marshal.Copy(new byte[bytes.Length], 0, blob, bytes.Length);
            foreach (var memory in new[] { blob, target, user }) Marshal.FreeHGlobal(memory);
        }
    }

    /// <summary>Keeps a text of any length, such as the login of ChatGPT.</summary>
    public static void WriteLong(string name, string secret)
    {
        // Every part is plain letters, so that none is cut in the middle of a character.
        var text = Convert.ToBase64String(Encoding.UTF8.GetBytes(secret));
        var parts = text.Chunk(Most).Select(c => new string(c)).ToArray();
        for (var i = 0; i < parts.Length; i++) Write($"{name}.{i}", parts[i]);
        Write(name, $"{parts.Length}");
        for (var i = parts.Length; Delete($"{name}.{i}"); i++) { }
    }

    public static string? ReadLong(string name)
    {
        if (!int.TryParse(Read(name), out var count) || count is < 1 or > 40) return null;
        var parts = Enumerable.Range(0, count).Select(i => Read($"{name}.{i}")).ToArray();
        try { return parts.Contains(null) ? null : Encoding.UTF8.GetString(Convert.FromBase64String(string.Concat(parts))); }
        catch (FormatException) { return null; }
    }

    public static void DeleteLong(string name)
    {
        for (var i = 0; Delete($"{name}.{i}"); i++) { }
        Delete(name);
    }

    /// <returns>False when there was none.</returns>
    public static bool Delete(string name) => CredDelete(Prefix + name, Generic, 0);

    const int Generic = 1;

    [StructLayout(LayoutKind.Sequential)]
    struct Credential
    {
        public int Flags, Type;
        public nint Target, Comment;
        public long LastWritten;
        public int Size;
        public nint Blob;
        public int Persist, AttributeCount;
        public nint Attributes, Alias, UserName;
    }

    [LibraryImport("advapi32.dll", EntryPoint = "CredReadW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredRead(string target, int type, int flags, out nint credential);
    [LibraryImport("advapi32.dll", EntryPoint = "CredWriteW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredWrite(ref Credential credential, int flags);
    [LibraryImport("advapi32.dll", EntryPoint = "CredDeleteW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredDelete(string target, int type, int flags);
    [LibraryImport("advapi32.dll")]
    private static partial void CredFree(nint credential);
}
