using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace UnityMcp.Control;

/// <summary>
/// A minimal HTTP/1.1 server on a loopback TcpListener: one request per connection, then close.
/// Written by hand rather than with HttpListener, whose Mono implementation in Unity is unreliable.
/// </summary>
public sealed class HttpServer(Router router, MainThread mainThread)
{
    private const int MaxHeaderBytes = 64 * 1024;
    private const int MaxBodyBytes = 4 * 1024 * 1024;

    /// <summary>How long a request may wait for the main thread. Loading screens can hold frames for a while.</summary>
    private static readonly TimeSpan MainThreadTimeout = TimeSpan.FromSeconds(30);

    private TcpListener m_Listener;
    private Thread m_Thread;
    private volatile bool m_Running;

    public int Port { get; private set; }

    /// <summary>Binds the first free port in [firstPort, firstPort + attempts). Returns the port, or 0.</summary>
    public int Start(int firstPort, int attempts)
    {
        for (int port = firstPort; port < firstPort + attempts; port++)
        {
            try
            {
                TcpListener listener = new TcpListener(IPAddress.Loopback, port);
                listener.Start();
                m_Listener = listener;
                Port = port;
                break;
            }
            catch (SocketException)
            {
                // taken: try the next one
            }
        }

        if (m_Listener == null)
        {
            return 0;
        }

        m_Running = true;
        m_Thread = new Thread(AcceptLoop) { IsBackground = true, Name = "Control HTTP" };
        m_Thread.Start();
        return Port;
    }

    public void Stop()
    {
        m_Running = false;
        try
        {
            m_Listener?.Stop();
        }
        catch (Exception)
        {
            // shutting down anyway
        }
    }

    private void AcceptLoop()
    {
        while (m_Running)
        {
            TcpClient client;
            try
            {
                client = m_Listener.AcceptTcpClient();
            }
            catch (Exception)
            {
                if (!m_Running)
                {
                    return;
                }

                continue;
            }

            ThreadPool.QueueUserWorkItem(_ => Serve(client));
        }
    }

    private void Serve(TcpClient client)
    {
        using (client)
        {
            try
            {
                client.ReceiveTimeout = 10000;
                client.SendTimeout = 30000;
                NetworkStream stream = client.GetStream();

                HttpRequest request = ReadRequest(stream);
                HttpResponse response = request == null ? HttpResponse.Error(400, "bad request") : Dispatch(request);
                WriteResponse(stream, response);
            }
            catch (Exception e)
            {
                ControlPlugin.Log.LogWarning($"HTTP connection failed: {e.Message}");
            }
        }
    }

    private HttpResponse Dispatch(HttpRequest request)
    {
        if (!router.TryGet(request.Method, request.Path, out Router.Route route))
        {
            return router.PathExists(request.Path)
                ? HttpResponse.Error(405, $"{request.Method} not allowed on {request.Path}")
                : HttpResponse.Error(404, $"no route {request.Path}; GET / lists them");
        }

        HttpResponse result = null;
        using ManualResetEventSlim done = new ManualResetEventSlim(false);
        int responded = 0;

        void Respond(HttpResponse response)
        {
            if (Interlocked.Exchange(ref responded, 1) == 1)
            {
                return; // a handler answered twice: keep the first
            }

            result = response;
            try
            {
                done.Set();
            }
            catch (ObjectDisposedException)
            {
                // the HTTP thread already gave up waiting
            }
        }

        void Run()
        {
            try
            {
                route.Handler(request, Respond);
            }
            catch (ApiException e)
            {
                Respond(HttpResponse.Error(e.Status, e.Message));
            }
            catch (Exception e)
            {
                ControlPlugin.Log.LogError($"{request.Method} {request.Path} failed: {e}");
                Respond(HttpResponse.Error(500, e.ToString()));
            }
        }

        if (route.OffMainThread)
        {
            Run();
        }
        else
        {
            mainThread.Enqueue(Run);
        }

        if (!done.Wait(MainThreadTimeout))
        {
            Interlocked.Exchange(ref responded, 1);
            return HttpResponse.Error(504, $"the game's main thread did not answer within {MainThreadTimeout.TotalSeconds}s (last frame {MainThread.Frame})");
        }

        return result;
    }

    private static HttpRequest ReadRequest(Stream stream)
    {
        // Read up to the blank line that ends the headers
        List<byte> head = new List<byte>(1024);
        while (!EndsWithBlankLine(head))
        {
            int b = stream.ReadByte();
            if (b < 0 || head.Count > MaxHeaderBytes)
            {
                return null;
            }

            head.Add((byte)b);
        }

        string[] lines = Encoding.ASCII.GetString(head.ToArray()).Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0)
        {
            return null;
        }

        string[] requestLine = lines[0].Split(' ');
        if (requestLine.Length < 2)
        {
            return null;
        }

        HttpRequest request = new HttpRequest { Method = requestLine[0].ToUpperInvariant() };

        string target = requestLine[1];
        int q = target.IndexOf('?');
        request.Path = Uri.UnescapeDataString(q < 0 ? target : target.Substring(0, q)).TrimEnd('/');
        if (request.Path.Length == 0)
        {
            request.Path = "/";
        }

        if (q >= 0)
        {
            foreach (string pair in target.Substring(q + 1).Split('&'))
            {
                if (pair.Length == 0)
                {
                    continue;
                }

                int eq = pair.IndexOf('=');
                string key = Uri.UnescapeDataString((eq < 0 ? pair : pair.Substring(0, eq)).Replace('+', ' '));
                string value = eq < 0 ? "true" : Uri.UnescapeDataString(pair.Substring(eq + 1).Replace('+', ' '));
                request.Query[key] = value;
            }
        }

        int contentLength = 0;
        for (int i = 1; i < lines.Length; i++)
        {
            int colon = lines[i].IndexOf(':');
            if (colon > 0 && lines[i].Substring(0, colon).Trim().Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
            {
                int.TryParse(lines[i].Substring(colon + 1).Trim(), out contentLength);
            }
        }

        if (contentLength > MaxBodyBytes)
        {
            return null;
        }

        if (contentLength > 0)
        {
            byte[] body = new byte[contentLength];
            int read = 0;
            while (read < contentLength)
            {
                int n = stream.Read(body, read, contentLength - read);
                if (n <= 0)
                {
                    return null;
                }

                read += n;
            }

            request.Body = Encoding.UTF8.GetString(body);
        }

        return request;
    }

    private static bool EndsWithBlankLine(List<byte> b)
    {
        int n = b.Count;
        return n >= 4 && b[n - 4] == '\r' && b[n - 3] == '\n' && b[n - 2] == '\r' && b[n - 1] == '\n';
    }

    private static void WriteResponse(Stream stream, HttpResponse response)
    {
        string reason = response.Status switch
        {
            200 => "OK",
            400 => "Bad Request",
            404 => "Not Found",
            405 => "Method Not Allowed",
            409 => "Conflict",
            500 => "Internal Server Error",
            504 => "Gateway Timeout",
            _ => "Status",
        };

        string header =
            $"HTTP/1.1 {response.Status} {reason}\r\n" +
            $"Content-Type: {response.ContentType}\r\n" +
            $"Content-Length: {response.Body.Length}\r\n" +
            "Connection: close\r\n\r\n";
        byte[] headerBytes = Encoding.ASCII.GetBytes(header);
        stream.Write(headerBytes, 0, headerBytes.Length);
        stream.Write(response.Body, 0, response.Body.Length);
        stream.Flush();
    }
}
