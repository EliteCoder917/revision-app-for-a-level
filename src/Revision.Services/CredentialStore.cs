using System.Runtime.InteropServices;
using System.Text;
namespace Revision.Services;

public interface ICredentialStore { string? Read(string name); void Write(string name, string value); void Delete(string name); }
public sealed class MemoryCredentials : ICredentialStore { readonly Dictionary<string, string> _d = []; public string? Read(string n) => _d.GetValueOrDefault(n); public void Write(string n, string v) => _d[n] = v; public void Delete(string n) => _d.Remove(n); }

/// <summary>Keeps session tokens in Windows Credential Manager. Passwords are never stored. Long tokens are split across entries.</summary>
public sealed class WindowsCredentials(string prefix) : ICredentialStore
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct CREDENTIAL { public int Flags; public int Type; public string TargetName; public string? Comment; public long LastWritten; public int BlobSize; public IntPtr Blob; public int Persist; public int AttributeCount; public IntPtr Attributes; public string? TargetAlias; public string? UserName; }
    [DllImport("advapi32", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CredWriteW(ref CREDENTIAL c, int flags);
    [DllImport("advapi32", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CredReadW(string target, int type, int flags, out IntPtr cred);
    [DllImport("advapi32", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CredDeleteW(string target, int type, int flags);
    [DllImport("advapi32")] static extern void CredFree(IntPtr p);
    const int Chunk = 800; // Windows allows 2,560 bytes per entry
    string? One(string t) { if (!CredReadW(t, 1, 0, out var p)) return null; try { var c = Marshal.PtrToStructure<CREDENTIAL>(p); var b = new byte[c.BlobSize]; if (b.Length > 0) Marshal.Copy(c.Blob, b, 0, b.Length); return Encoding.UTF8.GetString(b); } finally { CredFree(p); } }
    public string? Read(string n) { var sb = new StringBuilder(); for (int i = 0; ; i++) { var s = One($"{prefix}/{n}/{i}"); if (s == null) return i == 0 ? null : sb.ToString(); sb.Append(s); } }
    public void Write(string n, string v)
    {
        Delete(n); for (int i = 0; i * Chunk < v.Length; i++)
        {
            var b = Encoding.UTF8.GetBytes(v.Substring(i * Chunk, Math.Min(Chunk, v.Length - i * Chunk))); var h = Marshal.AllocHGlobal(b.Length); Marshal.Copy(b, 0, h, b.Length);
            try { var c = new CREDENTIAL { Type = 1, TargetName = $"{prefix}/{n}/{i}", Blob = h, BlobSize = b.Length, Persist = 2, UserName = "session" }; if (!CredWriteW(ref c, 0)) throw new InvalidOperationException("Windows couldn't save your login. You'll need to log in again next time."); } finally { Marshal.FreeHGlobal(h); }
        }
    }
    public void Delete(string n) { for (int i = 0; CredDeleteW($"{prefix}/{n}/{i}", 1, 0); i++) { } }
}
