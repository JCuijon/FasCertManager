// Wire format between the WinUI app and the FAS helper (one JSON document per line on stdin/stdout).
//   request : { "id": 1, "cmd": "list", "args": { ... } }
//   response: { "id": 1, "ok": true,  "data": { ... } }
//             { "id": 1, "ok": false, "error": "message", "code": "AccessDenied" }
using System;
using System.Collections.Generic;

namespace FasCertManager.Protocol
{
    public static class Cmd
    {
        public const string Init = "init";           // args: dllPath            -> InitResult
        public const string Servers = "servers";     // args: Conn               -> { servers: [ "fas1.corp" ] }
        public const string List = "list";           // args: Conn, max          -> { certs: [ CertDto ] }
        public const string Failover = "failover";   // args: upn                -> { servers: [ ... ], error }
        public const string Delete = "delete";       // args: Conn, upn, rule, definition, securityContext -> { deleted: n }
        public const string Quit = "quit";
    }

    public static class ErrorCode
    {
        public const string AccessDenied = "AccessDenied";
        public const string Unreachable = "Unreachable";
        public const string ModuleMissing = "ModuleMissing";
        public const string Other = "Other";
    }

    /// <summary>Connection to one FAS server (address plus optional alternate credentials).</summary>
    public sealed class Conn
    {
        public string Address = "";
        public string UserName = "";
        public string Password = "";
        public bool HasCredentials { get { return !string.IsNullOrEmpty(UserName); } }

        public Dictionary<string, object> ToJson()
        {
            var d = new Dictionary<string, object>();
            d["address"] = Address ?? "";
            if (HasCredentials) { d["userName"] = UserName; d["password"] = Password ?? ""; }
            return d;
        }

        public static Conn FromJson(IDictionary<string, object> d)
        {
            return new Conn { Address = MiniJson.Str(d, "address"), UserName = MiniJson.Str(d, "userName"), Password = MiniJson.Str(d, "password") };
        }
    }

    public sealed class InitResult
    {
        public string Source = "";      // bundled | installed | preloaded
        public string Version = "";
        public string DllPath = "";
        public bool IsAdmin;
        public string MachineName = "";
        public string HostFqdn = "";
        public int CmdletCount;

        public Dictionary<string, object> ToJson()
        {
            return new Dictionary<string, object> {
                { "source", Source }, { "version", Version }, { "dllPath", DllPath }, { "isAdmin", IsAdmin },
                { "machineName", MachineName }, { "hostFqdn", HostFqdn }, { "cmdletCount", CmdletCount } };
        }

        public static InitResult FromJson(IDictionary<string, object> d)
        {
            return new InitResult {
                Source = MiniJson.Str(d, "source"), Version = MiniJson.Str(d, "version"), DllPath = MiniJson.Str(d, "dllPath"),
                IsAdmin = MiniJson.Bool(d, "isAdmin"), MachineName = MiniJson.Str(d, "machineName"), HostFqdn = MiniJson.Str(d, "hostFqdn"),
                CmdletCount = MiniJson.Int(d, "cmdletCount") };
        }
    }

    public sealed class Prop
    {
        public string Name = "";
        public string Value = "";
    }

    /// <summary>One certificate as returned by Get-FasUserCertificate (plus parsed X.509 details).</summary>
    public sealed class CertDto
    {
        public string Upn = "";
        public string Rule = "";
        public string Definition = "";
        public string SecurityContext = "";
        public string Expiry = "";
        public string Serial = "";
        public string Thumbprint = "";
        public string CertB64 = "";      // DER bytes, base64 - empty when FAS did not return the certificate body
        public string Subject = "";
        public string Issuer = "";
        public string ValidFrom = "";
        public string ValidTo = "";
        public string SigAlg = "";
        public List<Prop> Props = new List<Prop>();

        public bool HasBody { get { return !string.IsNullOrEmpty(CertB64); } }

        public Dictionary<string, object> ToJson()
        {
            var props = new List<object>();
            foreach (var p in Props) props.Add(new Dictionary<string, object> { { "n", p.Name }, { "v", p.Value } });
            return new Dictionary<string, object> {
                { "upn", Upn }, { "rule", Rule }, { "definition", Definition }, { "securityContext", SecurityContext },
                { "expiry", Expiry }, { "serial", Serial }, { "thumbprint", Thumbprint }, { "certB64", CertB64 },
                { "subject", Subject }, { "issuer", Issuer }, { "validFrom", ValidFrom }, { "validTo", ValidTo },
                { "sigAlg", SigAlg }, { "props", props } };
        }

        public static CertDto FromJson(IDictionary<string, object> d)
        {
            var c = new CertDto {
                Upn = MiniJson.Str(d, "upn"), Rule = MiniJson.Str(d, "rule"), Definition = MiniJson.Str(d, "definition"),
                SecurityContext = MiniJson.Str(d, "securityContext"), Expiry = MiniJson.Str(d, "expiry"), Serial = MiniJson.Str(d, "serial"),
                Thumbprint = MiniJson.Str(d, "thumbprint"), CertB64 = MiniJson.Str(d, "certB64"), Subject = MiniJson.Str(d, "subject"),
                Issuer = MiniJson.Str(d, "issuer"), ValidFrom = MiniJson.Str(d, "validFrom"), ValidTo = MiniJson.Str(d, "validTo"),
                SigAlg = MiniJson.Str(d, "sigAlg") };
            foreach (var o in MiniJson.List(d, "props"))
            {
                var pd = o as Dictionary<string, object>;
                if (pd != null) c.Props.Add(new Prop { Name = MiniJson.Str(pd, "n"), Value = MiniJson.Str(pd, "v") });
            }
            return c;
        }
    }

    public sealed class Request
    {
        public int Id;
        public string Cmd = "";
        public Dictionary<string, object> Args = new Dictionary<string, object>();

        public string ToLine()
        {
            return MiniJson.Write(new Dictionary<string, object> { { "id", Id }, { "cmd", Cmd }, { "args", Args } });
        }

        public static Request FromLine(string line)
        {
            var d = MiniJson.ParseObject(line);
            return new Request { Id = MiniJson.Int(d, "id"), Cmd = MiniJson.Str(d, "cmd"), Args = MiniJson.Obj(d, "args") };
        }
    }

    public sealed class Response
    {
        public int Id;
        public bool Ok;
        public string Error = "";
        public string Code = "";
        public Dictionary<string, object> Data = new Dictionary<string, object>();

        public string ToLine()
        {
            var d = new Dictionary<string, object> { { "id", Id }, { "ok", Ok } };
            if (Ok) d["data"] = Data; else { d["error"] = Error; d["code"] = Code; }
            return MiniJson.Write(d);
        }

        public static Response FromLine(string line)
        {
            var d = MiniJson.ParseObject(line);
            return new Response {
                Id = MiniJson.Int(d, "id"), Ok = MiniJson.Bool(d, "ok"), Error = MiniJson.Str(d, "error"),
                Code = MiniJson.Str(d, "code"), Data = MiniJson.Obj(d, "data") };
        }
    }

    public static class ServerName
    {
        /// <summary>Short (host) name, lower-cased - used to compare "fas1" with "fas1.corp.local".</summary>
        public static string Short(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "";
            string n = name.Trim();
            int dot = n.IndexOf('.');
            return (dot > 0 ? n.Substring(0, dot) : n).ToLowerInvariant();
        }

        public static bool IsLoopback(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return true;
            string n = name.Trim().ToLowerInvariant();
            return n == "localhost" || n == "." || n == "127.0.0.1" || n == "::1";
        }
    }
}
