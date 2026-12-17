// Shape-only stub of the Citrix FAS API, with the exact signatures read from the cmdlet DLL's metadata (compile check on Linux only).
using System;
using System.Collections.Generic;
using System.Net;
namespace Citrix.Authentication.UserCredentialServices
{
    public class KeyInfo { public string Provider { get; set; } public int KeyLength { get; set; } }
    public class CachedUserCertificate
    {
        public string UserPrincipalName { get; set; } public string Role { get; set; } public string CertificateDefinition { get; set; }
        public string SecurityContext { get; set; } public byte[] Certificate { get; set; } public KeyInfo PrivateKeyInfo { get; set; }
    }
    public interface IUserCredentialServiceAdministration
    {
        CachedUserCertificate[] ListUserCertificates(string a, string b, string c, int max);
        CachedUserCertificate[] ListUserCertificates2(string a, string b, string c, string d, bool keyInfo, int max);
        void RemoveUserCertificates(string a, string b, string c);
        void RemoveUserCertificates2(string a, string b, string c, string d);
    }
    public class FederatedAuthenticationServer
    {
        public string Address { get; set; } public int Index { get; set; } public NetworkCredential Credentials { set { } }
        public static IList<FederatedAuthenticationServer> List() { return new List<FederatedAuthenticationServer>(); }
        public bool Probe(ref int i) { return true; }
    }
    public class UserCredentialServiceAdmin : FederatedAuthenticationServer
    {
        public static bool DefaultToLocalhostPolicy { get; set; } public static bool CheckAddressAgainstGpoPolicy { get; set; }
        public static UserCredentialServiceAdmin GetAdmin(string address, bool check) { return new UserCredentialServiceAdmin(); }
        public Citrix.Authentication.UserCredentialServices.Administration.IFasAdminClient CreateFasAdminClient() { return null; }
    }
    public static class SecureConnection { public static bool IsLocalhost(string s) { return false; } }
}
namespace Citrix.Authentication.UserCredentialServices.Administration
{
    public interface IFasAdminClient { }   // deliberately without base interfaces: the helper casts through object
}
