using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Citrix.Authentication.UserCredentialServices;
using Citrix.Authentication.UserCredentialServices.Administration;
using FasCertManager.Protocol;

namespace FasCertManager.Helper
{
    /// <summary>
    /// Calls the Citrix FAS administration API directly - the same calls the Citrix PowerShell cmdlets make:
    ///   Get-FasUserCertificate    -> IUserCredentialServiceAdministration.ListUserCertificates / ListUserCertificates2
    ///   Remove-FasUserCertificate -> IUserCredentialServiceAdministration.RemoveUserCertificates / RemoveUserCertificates2
    ///   Get-FasServer             -> FederatedAuthenticationServer.List()
    ///   Get-FasServerForUser      -> SHA-512 of "&lt;upn&gt;_0" / "&lt;upn&gt;_1" over FederatedAuthenticationServer.List()
    /// Only this class touches Citrix types, so the Citrix assemblies are not loaded until <see cref="FasHost.Init"/> has set up the probe folders.
    /// </summary>
    internal static class FasApi
    {
        public static string ApiVersion()
        {
            return typeof(UserCredentialServiceAdmin).Assembly.GetName().Version.ToString();
        }

        private static string Null(string s) { return string.IsNullOrWhiteSpace(s) ? null : s; }

        /// <summary>Opens an admin client for the server (optionally with alternate credentials), runs <paramref name="action"/> and disposes the client.</summary>
        private static T WithClient<T>(Conn conn, string address, Func<IUserCredentialServiceAdministration, T> action)
        {
            bool check = UserCredentialServiceAdmin.CheckAddressAgainstGpoPolicy && !SecureConnection.IsLocalhost(address);
            UserCredentialServiceAdmin admin = UserCredentialServiceAdmin.GetAdmin(address, check);
            if (admin == null)
                throw new FasException("Unknown server: '" + address + "'. The address was not found in the FAS GPO. Add the server to the GPO, or turn off checking against the GPO (Set-FasAdministrationPolicy).", ErrorCode.Other);
            if (conn != null && conn.HasCredentials)
                admin.Credentials = new NetworkCredential(conn.UserName, conn.Password ?? "");

            var client = admin.CreateFasAdminClient();
            try { return action((IUserCredentialServiceAdministration)(object)client); }
            finally { var d = client as IDisposable; if (d != null) { try { d.Dispose(); } catch { } } }
        }

        // ------------------------------------------------------------------ servers
        public static List<string> ListServers()
        {
            var list = new List<string>();
            foreach (FederatedAuthenticationServer s in FederatedAuthenticationServer.List())
                if (!string.IsNullOrWhiteSpace(s.Address)) list.Add(s.Address.Trim());
            return list;
        }

        /// <summary>Primary and failover server for a user, exactly like Get-FasServerForUser.</summary>
        public static void ServersForUser(string upn, out string server, out string failover)
        {
            var servers = new List<string>(ListServers());
            server = null; failover = null;
            string user = (upn ?? "").ToLowerInvariant();
            using (var sha = new SHA512CryptoServiceProvider())
            {
                if (servers.Count > 0)
                {
                    int i = Index(sha.ComputeHash(Encoding.Unicode.GetBytes(user + "_0")), servers.Count);
                    server = servers[i];
                    servers.RemoveAt(i);
                }
                if (servers.Count > 0)
                {
                    int i = Index(sha.ComputeHash(Encoding.Unicode.GetBytes(user + "_1")), servers.Count);
                    failover = servers[i];
                }
            }
        }

        private static int Index(byte[] hash, int count)
        {
            return (int)Math.Floor(((hash[0] & 0xFF) * (double)count) / 256.0);
        }

        // ------------------------------------------------------------------ certificates
        public static List<CertDto> ListCertificates(Conn conn, string address, int max)
        {
            return WithClient(conn, address, svc =>
            {
                // same choice as the cmdlet: the V1 call unless a security context filter / key info is requested
                CachedUserCertificate[] certs = svc.ListUserCertificates(null, null, null, max);
                var list = new List<CertDto>();
                if (certs != null) foreach (var c in certs) if (c != null) list.Add(ToDto(c));
                return list;
            });
        }

        public static void RemoveCertificate(Conn conn, string address, string upn, string rule, string definition, string securityContext)
        {
            WithClient<object>(conn, address, svc =>
            {
                if (Null(securityContext) != null) svc.RemoveUserCertificates2(Null(upn), Null(rule), Null(definition), Null(securityContext));
                else svc.RemoveUserCertificates(Null(upn), Null(rule), Null(definition));
                return null;
            });
        }

        private static CertDto ToDto(CachedUserCertificate c)
        {
            var dto = new CertDto
            {
                Upn = c.UserPrincipalName ?? "",
                Rule = c.Role ?? "",
                Definition = c.CertificateDefinition ?? "",
                SecurityContext = c.SecurityContext ?? ""
            };

            byte[] der = null;
            try
            {
                byte[] raw = c.Certificate;
                if (raw != null && raw.Length > 0)
                {
                    using (var x = new X509Certificate2(raw))
                    {
                        der = x.RawData;
                        dto.Serial = x.SerialNumber;
                        dto.Thumbprint = x.Thumbprint;
                        dto.Subject = x.Subject;
                        dto.Issuer = x.Issuer;
                        dto.ValidFrom = x.NotBefore.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                        dto.ValidTo = x.NotAfter.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                        dto.Expiry = x.NotAfter.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
                        dto.SigAlg = x.SignatureAlgorithm != null ? x.SignatureAlgorithm.FriendlyName : "";
                    }
                }
            }
            catch { der = null; }
            if (der != null) dto.CertB64 = Convert.ToBase64String(der);

            // every public property of the FAS object for the "Show certificate" window
            foreach (PropertyInfo p in c.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (p.GetIndexParameters().Length > 0) continue;
                string value;
                try { value = Format(p.GetValue(c, null)); } catch { value = "(unreadable)"; }
                dto.Props.Add(new Prop { Name = p.Name, Value = value });
            }
            return dto;
        }

        private static string Format(object v)
        {
            if (v == null) return "";
            var bytes = v as byte[];
            if (bytes != null) return "[binary data, " + bytes.Length + " bytes]";
            var s = v as string;
            if (s != null) return s.Length > 400 ? s.Substring(0, 400) + "..." : s;
            if (v is DateTime) return ((DateTime)v).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            if (v is IConvertible || v is Guid) return Convert.ToString(v, CultureInfo.InvariantCulture);
            // nested object such as the private key info: "Name=Value, ..."
            var parts = new List<string>();
            foreach (PropertyInfo p in v.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (p.GetIndexParameters().Length > 0) continue;
                try { parts.Add(p.Name + "=" + Convert.ToString(p.GetValue(v, null), CultureInfo.InvariantCulture)); } catch { }
            }
            return parts.Count > 0 ? string.Join(", ", parts) : v.ToString();
        }
    }
}
