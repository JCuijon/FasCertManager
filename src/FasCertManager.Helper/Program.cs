using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FasCertManager.Protocol;

namespace FasCertManager.Helper
{
    /// <summary>
    /// Reads one JSON request per line on stdin and answers with one JSON line on stdout.
    /// Requests are handled one at a time. Exits when stdin closes (i.e. when the app exits).
    /// </summary>
    internal static class Program
    {
        private static int Main(string[] args)
        {
            var utf8 = new UTF8Encoding(false);
            var stdin = new StreamReader(Console.OpenStandardInput(), utf8);
            var stdout = new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true, NewLine = "\n" };

            var host = new FasHost();
            {
                string line;
                while ((line = stdin.ReadLine()) != null)
                {
                    if (line.Length == 0) continue;
                    Response resp;
                    bool quit = false;
                    try
                    {
                        Request req = Request.FromLine(line);
                        quit = req.Cmd == Cmd.Quit;
                        resp = quit ? new Response { Id = req.Id, Ok = true } : Dispatch(host, req);
                    }
                    catch (Exception ex)
                    {
                        resp = new Response { Ok = false, Error = ex.Message, Code = ErrorCode.Other };
                    }
                    stdout.WriteLine(resp.ToLine());
                    if (quit) break;
                }
            }
            return 0;
        }

        private static Response Dispatch(FasHost host, Request req)
        {
            var resp = new Response { Id = req.Id, Ok = true };
            try
            {
                switch (req.Cmd)
                {
                    case Cmd.Init:
                        resp.Data = host.Init(MiniJson.Str(req.Args, "dllPath")).ToJson();
                        break;

                    case Cmd.Servers:
                    {
                        var servers = host.GetServers(Conn.FromJson(MiniJson.Obj(req.Args, "conn")));
                        resp.Data["servers"] = servers;
                        break;
                    }

                    case Cmd.List:
                    {
                        var certs = host.ListCertificates(Conn.FromJson(MiniJson.Obj(req.Args, "conn")), MiniJson.Int(req.Args, "max", 5000));
                        var arr = new List<object>();
                        foreach (var c in certs) arr.Add(c.ToJson());
                        resp.Data["certs"] = arr;
                        break;
                    }

                    case Cmd.Failover:
                    {
                        string error;
                        var servers = host.GetFailoverServers(MiniJson.Str(req.Args, "upn"), out error);
                        resp.Data["servers"] = servers;
                        resp.Data["error"] = error ?? "";
                        break;
                    }

                    case Cmd.Delete:
                        host.DeleteCertificate(
                            Conn.FromJson(MiniJson.Obj(req.Args, "conn")),
                            MiniJson.Str(req.Args, "upn"), MiniJson.Str(req.Args, "rule"),
                            MiniJson.Str(req.Args, "definition"), MiniJson.Str(req.Args, "securityContext"));
                        resp.Data["deleted"] = 1;
                        break;

                    default:
                        throw new FasException("Unknown command: " + req.Cmd, ErrorCode.Other);
                }
            }
            catch (FasException fe)
            {
                resp = new Response { Id = req.Id, Ok = false, Error = fe.Message, Code = fe.Code };
            }
            catch (Exception ex)
            {
                resp = new Response { Id = req.Id, Ok = false, Error = ex.Message, Code = FasHost.Classify(ex.Message) };
            }
            return resp;
        }
    }
}
