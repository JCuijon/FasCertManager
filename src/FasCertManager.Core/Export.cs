using System.Text;

namespace FasCertManager.Core;

public static class CertExport
{
    /// <summary>"Base-64 encoded X.509 (.cer)" - the same text the Windows export wizard writes (PEM, 64 chars per line, CRLF).</summary>
    public static string ToBase64Cer(byte[] der)
    {
        var b64 = Convert.ToBase64String(der, Base64FormattingOptions.InsertLineBreaks).Replace("\r\n", "\n").Replace("\n", "\r\n");
        // InsertLineBreaks is 76 per line; Windows uses 64 - re-wrap
        b64 = b64.Replace("\r\n", "");
        var sb = new StringBuilder("-----BEGIN CERTIFICATE-----\r\n");
        for (int i = 0; i < b64.Length; i += 64) sb.Append(b64, i, Math.Min(64, b64.Length - i)).Append("\r\n");
        sb.Append("-----END CERTIFICATE-----\r\n");
        return sb.ToString();
    }

    public static void Write(string path, byte[] der, bool base64)
    {
        if (base64) File.WriteAllText(path, ToBase64Cer(der), Encoding.ASCII);
        else File.WriteAllBytes(path, der);
    }

    public static string SafeFileName(string upn, string serial)
    {
        var bad = new HashSet<char>(Path.GetInvalidFileNameChars()) { '@', '\\', '/', ':', '*', '?', '"', '<', '>', '|' };
        string s = new string(((upn ?? "") + "_" + (serial ?? "")).Select(c => bad.Contains(c) ? '_' : c).ToArray()).Trim('_');
        return s.Length == 0 ? "fas-certificate" : s;
    }

    /// <summary>Plain-text dump used when FAS did not return the certificate body.</summary>
    public static string PropsAsText(IEnumerable<Protocol.Prop> props)
        => string.Join("\r\n", props.Select(p => $"{p.Name,-28}: {p.Value}"));
}
