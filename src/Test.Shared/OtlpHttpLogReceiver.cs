namespace Test.Shared
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// In-process OTLP/HTTP (protobuf) receiver that decodes ExportLogsServiceRequest bodies into
    /// <see cref="ReceivedLogRecord"/> values. It accepts a POST on any path and answers 200 with an empty
    /// body, so an OpenTelemetry exporter pointed at it treats every export as successful. Only the fields
    /// the log tests assert on are decoded; the wire reader skips everything else.
    /// </summary>
    public sealed class OtlpHttpLogReceiver : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Base URL (no path) to hand to an OTLP/HTTP exporter.
        /// </summary>
        public string Endpoint { get; }

        /// <summary>
        /// Every log record received so far, in arrival order.
        /// </summary>
        public IReadOnlyList<ReceivedLogRecord> Records
        {
            get { return _Records.ToArray(); }
        }

        /// <summary>
        /// Request paths the exporter posted to, in arrival order.
        /// </summary>
        public IReadOnlyList<string> Paths
        {
            get { return _Paths.ToArray(); }
        }

        #endregion

        #region Private-Members

        private readonly HttpListener _Listener = new HttpListener();
        private readonly ConcurrentQueue<ReceivedLogRecord> _Records = new ConcurrentQueue<ReceivedLogRecord>();
        private readonly ConcurrentQueue<string> _Paths = new ConcurrentQueue<string>();
        private readonly CancellationTokenSource _Cts = new CancellationTokenSource();
        private readonly Task _Loop;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Start a receiver on a free loopback port.
        /// </summary>
        public OtlpHttpLogReceiver()
        {
            int port = FreePort();
            Endpoint = "http://127.0.0.1:" + port;
            _Listener.Prefixes.Add(Endpoint + "/");
            _Listener.Start();
            _Loop = Task.Run(() => AcceptLoopAsync(_Cts.Token));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Wait until a record satisfying <paramref name="predicate"/> arrives or the timeout elapses.
        /// </summary>
        /// <param name="predicate">Record predicate.</param>
        /// <param name="timeout">Maximum wait.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>True when a matching record arrived.</returns>
        public async Task<bool> WaitForAsync(Func<ReceivedLogRecord, bool> predicate, TimeSpan timeout, CancellationToken ct)
        {
            DateTime deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline)
            {
                if (_Records.Any(predicate)) return true;
                await Task.Delay(50, ct).ConfigureAwait(false);
            }
            return _Records.Any(predicate);
        }

        /// <summary>
        /// Stop listening.
        /// </summary>
        public void Dispose()
        {
            _Cts.Cancel();
            try { _Listener.Stop(); } catch { }
            try { _Listener.Close(); } catch { }
            try { _Loop.Wait(2000); } catch { }
            _Cts.Dispose();
        }

        #endregion

        #region Private-Methods

        private static int FreePort()
        {
            TcpListener probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            return port;
        }

        private async Task AcceptLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                HttpListenerContext context;
                try
                {
                    context = await _Listener.GetContextAsync().ConfigureAwait(false);
                }
                catch
                {
                    return;
                }

                try
                {
                    _Paths.Enqueue(context.Request.Url?.AbsolutePath ?? String.Empty);
                    byte[] body;
                    using (MemoryStream ms = new MemoryStream())
                    {
                        await context.Request.InputStream.CopyToAsync(ms, ct).ConfigureAwait(false);
                        body = ms.ToArray();
                    }

                    foreach (ReceivedLogRecord record in DecodeExportLogsRequest(body)) _Records.Enqueue(record);

                    context.Response.StatusCode = 200;
                    context.Response.ContentType = "application/x-protobuf";
                    context.Response.ContentLength64 = 0;
                }
                catch
                {
                    context.Response.StatusCode = 400;
                }
                finally
                {
                    try { context.Response.Close(); } catch { }
                }
            }
        }

        // ExportLogsServiceRequest { repeated ResourceLogs resource_logs = 1; }
        // ResourceLogs { Resource resource = 1; repeated ScopeLogs scope_logs = 2; }
        // Resource { repeated KeyValue attributes = 1; }
        // ScopeLogs { InstrumentationScope scope = 1; repeated LogRecord log_records = 2; }
        // LogRecord { fixed64 time_unix_nano = 1; SeverityNumber severity_number = 2; string severity_text = 3;
        //             AnyValue body = 5; repeated KeyValue attributes = 6; fixed32 flags = 8;
        //             bytes trace_id = 9; bytes span_id = 10; }
        private static List<ReceivedLogRecord> DecodeExportLogsRequest(byte[] body)
        {
            List<ReceivedLogRecord> records = new List<ReceivedLogRecord>();
            foreach (Field resourceLogs in Fields(body, 0, body.Length).Where(f => f.Number == 1))
            {
                Dictionary<string, string> resource = new Dictionary<string, string>(StringComparer.Ordinal);
                List<Field> rlFields = Fields(body, resourceLogs.Offset, resourceLogs.Length);

                foreach (Field res in rlFields.Where(f => f.Number == 1))
                {
                    foreach (Field kv in Fields(body, res.Offset, res.Length).Where(f => f.Number == 1))
                    {
                        KeyValuePair<string, string> pair = DecodeKeyValue(body, kv);
                        resource[pair.Key] = pair.Value;
                    }
                }

                foreach (Field scopeLogs in rlFields.Where(f => f.Number == 2))
                {
                    foreach (Field logRecord in Fields(body, scopeLogs.Offset, scopeLogs.Length).Where(f => f.Number == 2))
                    {
                        ReceivedLogRecord record = new ReceivedLogRecord { Resource = resource };
                        foreach (Field f in Fields(body, logRecord.Offset, logRecord.Length))
                        {
                            switch (f.Number)
                            {
                                case 2: record.SeverityNumber = (int)f.Varint; break;
                                case 3: record.SeverityText = Encoding.UTF8.GetString(body, f.Offset, f.Length); break;
                                case 5: record.Body = DecodeAnyValue(body, f); break;
                                case 6:
                                    KeyValuePair<string, string> attr = DecodeKeyValue(body, f);
                                    record.Attributes[attr.Key] = attr.Value;
                                    break;
                                case 9: record.TraceId = Hex(body, f.Offset, f.Length); break;
                                case 10: record.SpanId = Hex(body, f.Offset, f.Length); break;
                            }
                        }
                        records.Add(record);
                    }
                }
            }
            return records;
        }

        // KeyValue { string key = 1; AnyValue value = 2; }
        private static KeyValuePair<string, string> DecodeKeyValue(byte[] buf, Field kv)
        {
            string key = String.Empty;
            string value = String.Empty;
            foreach (Field f in Fields(buf, kv.Offset, kv.Length))
            {
                if (f.Number == 1) key = Encoding.UTF8.GetString(buf, f.Offset, f.Length);
                else if (f.Number == 2) value = DecodeAnyValue(buf, f);
            }
            return new KeyValuePair<string, string>(key, value);
        }

        // AnyValue { string string_value = 1; bool bool_value = 2; int64 int_value = 3; double double_value = 4; ... }
        private static string DecodeAnyValue(byte[] buf, Field any)
        {
            foreach (Field f in Fields(buf, any.Offset, any.Length))
            {
                switch (f.Number)
                {
                    case 1: return Encoding.UTF8.GetString(buf, f.Offset, f.Length);
                    case 2: return f.Varint != 0 ? "true" : "false";
                    case 3: return ((long)f.Varint).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    case 4: return BitConverter.Int64BitsToDouble((long)f.Varint).ToString(System.Globalization.CultureInfo.InvariantCulture);
                }
            }
            return String.Empty;
        }

        private static string Hex(byte[] buf, int offset, int length)
        {
            StringBuilder sb = new StringBuilder(length * 2);
            for (int i = 0; i < length; i++) sb.Append(buf[offset + i].ToString("x2", System.Globalization.CultureInfo.InvariantCulture));
            return sb.ToString();
        }

        private static List<Field> Fields(byte[] buf, int offset, int length)
        {
            List<Field> fields = new List<Field>();
            int pos = offset;
            int end = offset + length;
            while (pos < end)
            {
                ulong tag = ReadVarint(buf, ref pos);
                int number = (int)(tag >> 3);
                int wire = (int)(tag & 7);
                Field field = new Field { Number = number };
                switch (wire)
                {
                    case 0:
                        field.Varint = ReadVarint(buf, ref pos);
                        break;
                    case 1:
                        field.Varint = BitConverter.ToUInt64(buf, pos);
                        pos += 8;
                        break;
                    case 2:
                        int len = (int)ReadVarint(buf, ref pos);
                        field.Offset = pos;
                        field.Length = len;
                        pos += len;
                        break;
                    case 5:
                        field.Varint = BitConverter.ToUInt32(buf, pos);
                        pos += 4;
                        break;
                    default:
                        throw new InvalidDataException("unsupported protobuf wire type " + wire);
                }
                fields.Add(field);
            }
            return fields;
        }

        private static ulong ReadVarint(byte[] buf, ref int pos)
        {
            ulong result = 0;
            int shift = 0;
            while (true)
            {
                byte b = buf[pos++];
                result |= (ulong)(b & 0x7F) << shift;
                if ((b & 0x80) == 0) return result;
                shift += 7;
            }
        }

        private struct Field
        {
            public int Number;
            public ulong Varint;
            public int Offset;
            public int Length;
        }

        #endregion
    }

    /// <summary>
    /// One decoded OTLP log record.
    /// </summary>
    public sealed class ReceivedLogRecord
    {
        /// <summary>Resource attributes of the batch the record arrived in.</summary>
        public IReadOnlyDictionary<string, string> Resource { get; set; } = new Dictionary<string, string>();

        /// <summary>OTLP severity number (Debug 5, Info 9, Warn 13, Error 17, Fatal 21).</summary>
        public int SeverityNumber { get; set; }

        /// <summary>Severity text.</summary>
        public string SeverityText { get; set; } = String.Empty;

        /// <summary>Body as a string.</summary>
        public string Body { get; set; } = String.Empty;

        /// <summary>Record attributes.</summary>
        public Dictionary<string, string> Attributes { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>Trace id as lowercase hex, or empty.</summary>
        public string TraceId { get; set; } = String.Empty;

        /// <summary>Span id as lowercase hex, or empty.</summary>
        public string SpanId { get; set; } = String.Empty;
    }
}
