using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Reflection;
using System.Security.Principal;
using System.Text.RegularExpressions;
using FasCertManager.Protocol;

namespace FasCertManager.Helper
{
    internal sealed class FasException : Exception
    {
        public readonly string Code;
        public FasException(string message, string code) : base(message) { Code = code; }
    }

    /// <summary>Finds the Citrix assemblies and runs the FAS operations (see <see cref="FasApi"/>).</summary>
    internal sealed class FasHost
    {
        private const string MainDll = "Citrix.Authentication.UserCredentialServices.dll";
        private const string PsDll = "Citrix.Authentication.UserCredentialServices.PowerShell.dll";

        private readonly List<string> _probe = new List<string>();
        private InitResult _init;

        public FasHost()
        {
            // Citrix assemblies are resolved from the probe folders (FasModule next to the app, an explicit folder, or an installed FAS)
            AppDomain.CurrentDomain.AssemblyResolve += OnResolve;
        }

        private Assembly OnResolve(object sender, ResolveEventArgs args)
        {
            string name = new AssemblyName(args.Name).Name;
            foreach (var dir in _probe)
            {
                string p = Path.Combine(dir, name + ".dll");
                if (File.Exists(p)) { try { return Assembly.LoadFrom(p); } catch { } }
            }
            return null;
        }

        // ------------------------------------------------------------------ module loading
        public InitResult Init(string pathArg)
        {
            if (_init != null) return _init;

            string source = null;
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            var candidates = new List<KeyValuePair<string, string>>();
            // 1) a folder given on the command line (--fas-module), 2) the installed FAS folder, 3) the app's own folder(s)
            if (!string.IsNullOrWhiteSpace(pathArg))
                candidates.Add(new KeyValuePair<string, string>(Directory.Exists(pathArg) ? pathArg : Path.GetDirectoryName(pathArg), "custom"));
            foreach (string pf in new[] { Environment.GetEnvironmentVariable("ProgramFiles"), Environment.GetEnvironmentVariable("ProgramFiles(x86)"), @"C:\Program Files" })
                if (!string.IsNullOrEmpty(pf))
                    candidates.Add(new KeyValuePair<string, string>(Path.Combine(pf, "Citrix", "Federated Authentication Service"), "installed"));
            candidates.Add(new KeyValuePair<string, string>(Path.Combine(baseDir, "FasModule"), "bundled"));
            candidates.Add(new KeyValuePair<string, string>(Path.GetFullPath(Path.Combine(baseDir, "..", "FasModule")), "bundled"));
            candidates.Add(new KeyValuePair<string, string>(Path.GetFullPath(Path.Combine(baseDir, "..")), "bundled"));
            candidates.Add(new KeyValuePair<string, string>(baseDir, "bundled"));

            string dir = null;
            foreach (var c in candidates)
            {
                try { if (!string.IsNullOrEmpty(c.Key) && File.Exists(Path.Combine(c.Key, MainDll))) { dir = c.Key; source = c.Value; break; } } catch { }
            }
            if (dir != null) _probe.Add(dir);

            string version;
            try { version = FasApi.ApiVersion(); }
            catch (Exception ex)
            {
                throw new FasException("The Citrix FAS DLLs were not found or could not be loaded (" + Describe(ex) + "). Install the Citrix FAS administration tools, or copy the DLLs next to the app (or into a 'FasModule' folder there) " +
                    "(" + MainDll + ", Citrix.Authentication.UserCredentialServices.Administration.dll, .Common.dll, Citrix.Authentication.CertificateTemplateAdministration.dll).", ErrorCode.ModuleMissing);
            }
            if (source == null) source = "gac";

            bool admin = false;
            try { using (var id = WindowsIdentity.GetCurrent()) admin = new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator); } catch { }

            _init = new InitResult
            {
                Source = source,
                Version = version,
                DllPath = dir != null ? Path.Combine(dir, MainDll) : "",
                IsAdmin = admin,
                MachineName = Environment.MachineName,
                HostFqdn = LocalFqdn(),
                CmdletCount = 0
            };
            return _init;
        }

        private void EnsureInit() { if (_init == null) Init(null); }

        public static string LocalFqdn()
        {
            try { var n = Dns.GetHostEntry("").HostName; if (!string.IsNullOrWhiteSpace(n)) return n; } catch { }
            return Environment.MachineName;
        }

        private static string RealServer(string address)
        {
            // never "localhost": use the real machine name (Kerberos needs it anyway)
            return ServerName.IsLoopback(address) ? LocalFqdn() : address.Trim();
        }

        // ------------------------------------------------------------------ errors
        internal static string Describe(Exception ex)
        {
            while (ex.InnerException != null && (ex is TargetInvocationException || ex is TypeInitializationException)) ex = ex.InnerException;
            return ex.Message;
        }

        private static string AllMessages(Exception ex)
        {
            var parts = new List<string>();
            while (ex != null) { parts.Add(ex.Message); ex = ex.InnerException; }
            return string.Join(" | ", parts);
        }

        public static string Classify(string text)
        {
            if (string.IsNullOrEmpty(text)) return ErrorCode.Other;
            if (Regex.IsMatch(text, "Access (is )?Denied|not authorized|unauthorized", RegexOptions.IgnoreCase)) return ErrorCode.AccessDenied;
            if (Regex.IsMatch(text, "endpoint|EndpointNotFound|actively refused|could not connect|timed out|no such host|name resolution|remote name could not be resolved", RegexOptions.IgnoreCase)) return ErrorCode.Unreachable;
            return ErrorCode.Other;
        }

        private static FasException Wrap(Exception ex)
        {
            var fe = ex as FasException;
            if (fe != null) return fe;
            return new FasException(Describe(ex), Classify(AllMessages(ex)));
        }

        // ------------------------------------------------------------------ operations
        public List<object> GetServers(Conn conn)
        {
            EnsureInit();
            try
            {
                var list = new List<object>();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var s in FasApi.ListServers()) if (seen.Add(s)) list.Add(RealServer(s));
                return list;
            }
            catch (Exception ex) { throw Wrap(ex); }
        }

        public List<CertDto> ListCertificates(Conn conn, int max)
        {
            EnsureInit();
            try { return FasApi.ListCertificates(conn, RealServer(conn.Address), max > 0 ? max : 5000); }
            catch (Exception ex) { throw Wrap(ex); }
        }

        /// <summary>Primary and failover server of a user (same as Get-FasServerForUser -UserPrincipalNames).</summary>
        public List<object> GetFailoverServers(string upn, out string error)
        {
            EnsureInit();
            error = null;
            var found = new List<object>();
            if (string.IsNullOrWhiteSpace(upn)) return found;
            try
            {
                string server, failover;
                FasApi.ServersForUser(upn, out server, out failover);
                if (!string.IsNullOrEmpty(server)) found.Add(RealServer(server));
                if (!string.IsNullOrEmpty(failover)) found.Add(RealServer(failover));
            }
            catch (Exception ex) { error = Describe(ex); }
            return found;
        }

        public void DeleteCertificate(Conn conn, string upn, string rule, string definition, string securityContext)
        {
            EnsureInit();
            // RemoveUserCertificates without filters removes ALL certificates - never allow that
            if (string.IsNullOrWhiteSpace(upn) && string.IsNullOrWhiteSpace(rule) && string.IsNullOrWhiteSpace(definition) && string.IsNullOrWhiteSpace(securityContext))
                throw new FasException("Refusing to delete: no filter values available (this would delete ALL certificates).", ErrorCode.Other);
            try { FasApi.RemoveCertificate(conn, RealServer(conn.Address), upn, rule, definition, securityContext); }
            catch (Exception ex) { throw Wrap(ex); }
        }
    }
}
