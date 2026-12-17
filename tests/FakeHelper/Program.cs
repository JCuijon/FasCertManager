// Stand-in for FasCertManager.Helper: same JSON-lines protocol, fake data. Used by the tests.
using System; using System.Collections.Generic; using System.IO; using System.Text;
using FasCertManager.Protocol;
class P {
  static List<CertDto> Certs(string server) {
    var l = new List<CertDto>();
    for (int i = 1; i <= 3; i++) l.Add(new CertDto { Upn = "user" + i + "@corp.local", Rule = "default", Definition = "Citrix_SmartcardLogon", SecurityContext = "ctx", Expiry = "2027-01-0" + i, Serial = server + i,
      Props = new List<Prop> { new Prop { Name = "UserPrincipalName", Value = "user" + i + "@corp.local" } } });
    return l;
  }
  static void Main() {
    var o = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
    string line;
    while ((line = Console.In.ReadLine()) != null) {
      var rq = Request.FromLine(line); var rs = new Response { Id = rq.Id, Ok = true };
      var conn = Conn.FromJson(MiniJson.Obj(rq.Args, "conn"));
      switch (rq.Cmd) {
        case "init": rs.Data = new InitResult { Source = "bundled", Version = "10.24.0.0", HostFqdn = "me.corp.local", IsAdmin = true, CmdletCount = 54 }.ToJson(); break;
        case "servers": rs.Data["servers"] = new List<object> { "fas1.corp.local", "fas2.corp.local" }; break;
        case "list":
          if (conn.Address == "denied") { rs.Ok = false; rs.Error = "Access Denied"; rs.Code = ErrorCode.AccessDenied; break; }
          var a = new List<object>(); foreach (var c in Certs(conn.Address)) a.Add(c.ToJson()); rs.Data["certs"] = a; break;
        case "failover": rs.Data["servers"] = new List<object> { "fas1.corp.local", "fas2.corp.local" }; rs.Data["error"] = ""; break;
        case "delete": Console.Error.WriteLine("delete " + conn.Address + " " + MiniJson.Str(rq.Args, "upn")); rs.Data["deleted"] = 1; break;
        case "quit": o.WriteLine(rs.ToLine()); return;
        default: rs.Ok = false; rs.Error = "unknown"; break;
      }
      o.WriteLine(rs.ToLine());
    }
  }
}
