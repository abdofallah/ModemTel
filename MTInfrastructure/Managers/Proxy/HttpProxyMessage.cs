using System.Globalization;
using System.Net;
using System.Text;

namespace MTInfrastructure.Managers.Proxy
{
    public class HttpProxyRequest
    {
        public string Method { get; set; } = string.Empty;
        public bool IsConnect { get; set; } = false;
        public string Host { get; set; } = string.Empty;
        public int Port { get; set; } = 0;
        public string Path { get; set; } = string.Empty;
        public string Authority { get; set; } = string.Empty;
        public string Version { get; set; } = string.Empty;
        public List<(string Name, string Value)> Headers { get; set; } = new List<(string Name, string Value)>();
        public HttpBody Body { get; set; } = HttpBody.None();
    }

    public class HttpProxyResponse
    {
        public int Status { get; set; } = 0;
        public byte[] Head { get; set; } = Array.Empty<byte>();
        public HttpBody Body { get; set; } = HttpBody.None();
    }

    public static class HttpProxyMessage
    {
        private static readonly HashSet<string> HopHeaders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Connection", "Proxy-Connection", "Keep-Alive", "Proxy-Authorization", "Proxy-Authenticate", "TE", "Upgrade"
        };

        public static HttpProxyRequest ParseRequest(byte[] head)
        {
            var (firstLine, headers) = ParseHead(head);
            var parts = firstLine.Split(' ');
            if (parts.Length != 3 || !IsToken(parts[0]) || parts[1].Length == 0 || parts[2] is not ("HTTP/1.1" or "HTTP/1.0"))
            {
                throw new ProxyProtocolException("The request line is not valid");
            }

            var request = new HttpProxyRequest { Method = parts[0], Headers = headers, Version = parts[2] };
            if (request.Method == "CONNECT")
            {
                if (!ProxyAddress.TryParseEndpoint(parts[1], null, out string host, out int port)) throw new ProxyProtocolException("The server name or port is not valid");
                (request.IsConnect, request.Host, request.Port) = (true, host, port);
                return request;
            }

            const string scheme = "http://";
            if (!parts[1].StartsWith(scheme, StringComparison.OrdinalIgnoreCase))
            {
                throw new ProxyProtocolException("This is a proxy. Send a full http:// address, or use CONNECT");
            }

            string target = parts[1][scheme.Length..];
            int pathStart = target.IndexOfAny(new[] { '/', '?', '#' });
            string authority = pathStart < 0 ? target : target[..pathStart];
            string path = pathStart < 0 ? "/" : target[pathStart..];
            int fragment = path.IndexOf('#');
            if (fragment >= 0) path = path[..fragment];
            if (!path.StartsWith('/')) path = "/" + path;
            if (!ProxyAddress.TryParseEndpoint(authority, 80, out string name, out int number)) throw new ProxyProtocolException("The server name or port is not valid");

            (request.Host, request.Port, request.Path, request.Authority) = (name, number, path, authority);
            request.Body = GetBody(headers, true);
            return request;
        }

        public static byte[] CreateRequestHead(HttpProxyRequest request)
        {
            var builder = new StringBuilder();
            builder.Append(request.Method).Append(' ').Append(request.Path).Append(' ').Append(request.Version).Append("\r\n");
            builder.Append("Host: ").Append(request.Authority).Append("\r\n");
            AppendHeaders(builder, request.Headers, "Host");
            builder.Append("Connection: close\r\n\r\n");
            return Encoding.Latin1.GetBytes(builder.ToString());
        }

        public static HttpProxyResponse ParseResponse(byte[] head, string method)
        {
            var (firstLine, headers) = ParseHead(head);
            if (firstLine.Length < 12 || !firstLine.StartsWith("HTTP/1.", StringComparison.Ordinal) || firstLine[8] != ' ' ||
                !int.TryParse(firstLine.AsSpan(9, 3), NumberStyles.None, CultureInfo.InvariantCulture, out int status) || status < 100 ||
                (firstLine.Length > 12 && firstLine[12] != ' '))
            {
                throw new ProxyProtocolException("The server's answer is not valid HTTP");
            }

            var builder = new StringBuilder();
            builder.Append(firstLine).Append("\r\n");
            AppendHeaders(builder, headers, null);
            if (status >= 200) builder.Append("Connection: close\r\n");
            builder.Append("\r\n");

            bool hasNoBody = status is < 200 or 204 or 304 || method == "HEAD";
            return new HttpProxyResponse
            {
                Status = status,
                Head = Encoding.Latin1.GetBytes(builder.ToString()),
                Body = hasNoBody ? HttpBody.None() : GetBody(headers, false)
            };
        }

        public static byte[] CreateErrorResponse(HttpStatusCode status, string reason, string code, string message, bool askForLogin)
        {
            byte[] body = Encoding.UTF8.GetBytes($"{message}\r\n");
            string login = askForLogin ? "Proxy-Authenticate: Basic realm=\"ModemTel proxy\", charset=\"UTF-8\"\r\n" : string.Empty;
            string head = $"HTTP/1.1 {(int)status} {reason}\r\n{login}X-ModemTel-Error: {code}\r\nContent-Type: text/plain; charset=utf-8\r\n" +
                $"Content-Length: {body.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n";
            return Encoding.ASCII.GetBytes(head).Concat(body).ToArray();
        }

        public static (string Username, string Password)? GetLogin(HttpProxyRequest request)
        {
            var values = request.Headers.Where(h => h.Name.Equals("Proxy-Authorization", StringComparison.OrdinalIgnoreCase)).Select(h => h.Value).ToList();
            if (values.Count != 1 || !values[0].StartsWith("Basic ", StringComparison.OrdinalIgnoreCase)) return null;

            var decoded = new byte[values[0].Length];
            if (!Convert.TryFromBase64String(values[0][6..].Trim(), decoded, out int length)) return null;

            string text = Encoding.UTF8.GetString(decoded, 0, length);
            int separator = text.IndexOf(':');
            return separator < 0 ? null : (text[..separator], text[(separator + 1)..]);
        }

        private static void AppendHeaders(StringBuilder builder, List<(string Name, string Value)> headers, string? excluded)
        {
            var named = headers.Where(h => h.Name.Equals("Connection", StringComparison.OrdinalIgnoreCase))
                .SelectMany(h => h.Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                .Where(n => !n.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) && !n.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var (name, value) in headers)
            {
                if (HopHeaders.Contains(name) || named.Contains(name) || name.Equals(excluded, StringComparison.OrdinalIgnoreCase)) continue;
                builder.Append(name).Append(": ").Append(value).Append("\r\n");
            }
        }

        private static (string FirstLine, List<(string Name, string Value)> Headers) ParseHead(byte[] head)
        {
            var lines = Encoding.Latin1.GetString(head, 0, head.Length - 4).Split("\r\n");
            if (lines.Any(l => l.Any(c => c is '\r' or '\n' or '\0'))) throw new ProxyProtocolException("The header is not valid");

            var headers = new List<(string Name, string Value)>();
            foreach (string line in lines.Skip(1))
            {
                int separator = line.IndexOf(':');
                if (separator <= 0 || !IsToken(line[..separator])) throw new ProxyProtocolException("The header is not valid");
                headers.Add((line[..separator], line[(separator + 1)..].Trim(' ', '\t')));
            }
            return (lines[0], headers);
        }

        private static HttpBody GetBody(List<(string Name, string Value)> headers, bool isRequest)
        {
            var encodings = headers.Where(h => h.Name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase)).Select(h => h.Value).ToList();
            var lengths = headers.Where(h => h.Name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)).Select(h => h.Value).Distinct().ToList();

            if (encodings.Count > 0)
            {
                if (encodings.Count > 1 || lengths.Count > 0 || !encodings[0].Equals("chunked", StringComparison.OrdinalIgnoreCase))
                {
                    throw new ProxyProtocolException("The body length is not clear");
                }
                return HttpBody.Chunked();
            }

            if (lengths.Count == 0) return isRequest ? HttpBody.None() : HttpBody.UntilClosed();
            if (lengths.Count > 1 || !long.TryParse(lengths[0], NumberStyles.None, CultureInfo.InvariantCulture, out long length))
            {
                throw new ProxyProtocolException("The body length is not clear");
            }
            return HttpBody.Fixed(length);
        }

        private static bool IsToken(string text)
        {
            return text.Length > 0 && text.All(c => char.IsAsciiLetterOrDigit(c) || "!#$%&'*+-.^_`|~".Contains(c));
        }
    }

    public class HttpBody
    {
        private enum ChunkState { Size, Extension, SizeEnd, Data, DataReturn, DataEnd, TrailerStart, Trailer, TrailerEnd, LastEnd }

        private readonly bool _isChunked;
        private readonly bool _endsWithConnection;
        private long _remaining;
        private ChunkState _state = ChunkState.Size;
        private int _sizeDigits = 0;
        private int _trailerBytes = 0;

        private HttpBody(bool isChunked, bool endsWithConnection, long remaining)
        {
            _isChunked = isChunked;
            _endsWithConnection = endsWithConnection;
            _remaining = remaining;
            IsComplete = !isChunked && !endsWithConnection && remaining == 0;
        }

        public bool IsComplete { get; private set; }
        public bool CanEndNow => IsComplete || _endsWithConnection;

        public static HttpBody None() => new HttpBody(false, false, 0);
        public static HttpBody Fixed(long length) => new HttpBody(false, false, length);
        public static HttpBody Chunked() => new HttpBody(true, false, 0);
        public static HttpBody UntilClosed() => new HttpBody(false, true, 0);

        public int Accept(ReadOnlySpan<byte> data)
        {
            if (IsComplete) return 0;
            if (_endsWithConnection) return data.Length;
            if (!_isChunked)
            {
                int count = (int)Math.Min(_remaining, data.Length);
                _remaining -= count;
                IsComplete = _remaining == 0;
                return count;
            }

            int position = 0;
            while (position < data.Length && !IsComplete)
            {
                if (_state == ChunkState.Data)
                {
                    int count = (int)Math.Min(_remaining, data.Length - position);
                    position += count;
                    _remaining -= count;
                    if (_remaining == 0) _state = ChunkState.DataReturn;
                    continue;
                }
                AcceptChunkByte(data[position++]);
            }
            return position;
        }

        private void AcceptChunkByte(byte value)
        {
            switch (_state)
            {
                case ChunkState.Size:
                    if (char.IsAsciiHexDigit((char)value))
                    {
                        if (++_sizeDigits > 15) throw Invalid();
                        _remaining = _remaining * 16 + Convert.ToInt32(((char)value).ToString(), 16);
                        break;
                    }
                    if (_sizeDigits == 0) throw Invalid();
                    if (value == '\r') _state = ChunkState.SizeEnd;
                    else if (value is (byte)';' or (byte)' ' or (byte)'\t') _state = ChunkState.Extension;
                    else throw Invalid();
                    break;
                case ChunkState.Extension:
                    if (value == '\n' || ++_trailerBytes > 16 * 1024) throw Invalid();
                    if (value == '\r') _state = ChunkState.SizeEnd;
                    break;
                case ChunkState.SizeEnd:
                    Expect(value, '\n');
                    _sizeDigits = 0;
                    _state = _remaining == 0 ? ChunkState.TrailerStart : ChunkState.Data;
                    break;
                case ChunkState.DataReturn:
                    Expect(value, '\r');
                    _state = ChunkState.DataEnd;
                    break;
                case ChunkState.DataEnd:
                    Expect(value, '\n');
                    _state = ChunkState.Size;
                    break;
                case ChunkState.TrailerStart:
                    if (value == '\n') throw Invalid();
                    _state = value == '\r' ? ChunkState.LastEnd : ChunkState.Trailer;
                    break;
                case ChunkState.Trailer:
                    if (value == '\n' || ++_trailerBytes > 16 * 1024) throw Invalid();
                    if (value == '\r') _state = ChunkState.TrailerEnd;
                    break;
                case ChunkState.TrailerEnd:
                    Expect(value, '\n');
                    _state = ChunkState.TrailerStart;
                    break;
                case ChunkState.LastEnd:
                    Expect(value, '\n');
                    IsComplete = true;
                    break;
            }
        }

        private static void Expect(byte value, char expected)
        {
            if (value != expected) throw Invalid();
        }

        private static ProxyProtocolException Invalid()
        {
            return new ProxyProtocolException("The chunked body is not valid");
        }
    }
}
