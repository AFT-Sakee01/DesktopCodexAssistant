using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal sealed class BoundedHttpTextResult
{
    public bool Success { get; set; }
    public int StatusCode { get; set; }
    public string ContentType { get; set; }
    public string Content { get; set; }
    public int Bytes { get; set; }
    public string ErrorCode { get; set; }
}

internal static class BoundedHttpTextReader
{
    internal const int AuthenticatedJsonMaxBytes = 512 * 1024;
    internal const int PublicJsonMaxBytes = 1024 * 1024;
    internal const int RssMaxBytes = 512 * 1024;
    internal const int HtmlMaxBytes = 2 * 1024 * 1024;
    internal const int SmallProbeMaxBytes = 256 * 1024;
    internal const int TinyProbeMaxBytes = 64 * 1024;

    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);

    internal static JavaScriptSerializer CreateJsonSerializer(int maxBodyBytes)
    {
        if (maxBodyBytes <= 0)
        {
            throw new ArgumentOutOfRangeException("maxBodyBytes");
        }

        return new JavaScriptSerializer
        {
            MaxJsonLength = maxBodyBytes,
            RecursionLimit = 64
        };
    }

    internal static BoundedHttpTextResult Execute(
        HttpWebRequest request,
        int maxBodyBytes,
        int deadlineMs,
        CancellationToken cancellationToken,
        byte[] requestBody = null)
    {
        if (request == null)
        {
            throw new ArgumentNullException("request");
        }

        ValidateLimits(maxBodyBytes, deadlineMs);
        request.AutomaticDecompression |= DecompressionMethods.GZip | DecompressionMethods.Deflate;
        request.Timeout = ClampTimeout(request.Timeout, deadlineMs);
        request.ReadWriteTimeout = ClampTimeout(request.ReadWriteTimeout, deadlineMs);

        int deadlineTriggered = 0;
        int cancellationTriggered = 0;
        using (CancellationTokenRegistration registration = cancellationToken.Register(delegate
        {
            Interlocked.Exchange(ref cancellationTriggered, 1);
            request.Abort();
        }))
        using (Timer deadlineTimer = new Timer(delegate
        {
            Interlocked.Exchange(ref deadlineTriggered, 1);
            request.Abort();
        }, null, deadlineMs, Timeout.Infinite))
        {
            HttpWebResponse response = null;
            try
            {
                try
                {
                    // POST bodies must be written AFTER headers/timeouts are configured and under
                    // the same abort deadline as the response. HttpWebRequest rejects header changes
                    // after GetRequestStream, and an unbounded body write defeats cancellation.
                    if (requestBody != null)
                    {
                        request.ContentLength = requestBody.Length;
                        using (Stream stream = request.GetRequestStream())
                            stream.Write(requestBody, 0, requestBody.Length);
                    }
                    response = (HttpWebResponse)request.GetResponse();
                }
                catch (WebException ex)
                {
                    response = ex.Response as HttpWebResponse;
                    if (response == null)
                    {
                        return Failure(ClassifyRequestFailure(
                            ex,
                            Interlocked.CompareExchange(ref cancellationTriggered, 0, 0) != 0,
                            Interlocked.CompareExchange(ref deadlineTriggered, 0, 0) != 0));
                    }
                }

                BoundedHttpTextResult result = ReadResponseBody(
                    response,
                    maxBodyBytes,
                    deadlineMs,
                    cancellationToken);
                result.StatusCode = (int)response.StatusCode;
                if (result.ErrorCode.Length == 0 &&
                    (result.StatusCode < 200 || result.StatusCode >= 300))
                {
                    result.Success = false;
                    result.ErrorCode = "HTTP_STATUS";
                }

                return result;
            }
            catch (WebException ex)
            {
                return Failure(ClassifyRequestFailure(
                    ex,
                    Interlocked.CompareExchange(ref cancellationTriggered, 0, 0) != 0,
                    Interlocked.CompareExchange(ref deadlineTriggered, 0, 0) != 0));
            }
            catch (OperationCanceledException)
            {
                return Failure(cancellationToken.IsCancellationRequested ? "CANCELLED" : "BODY_DEADLINE");
            }
            catch (IOException ex)
            {
                return Failure(ClassifyIoFailure(
                    ex,
                    Interlocked.CompareExchange(ref deadlineTriggered, 0, 0) != 0));
            }
            finally
            {
                if (response != null)
                {
                    response.Dispose();
                }
            }
        }
    }

    internal static async Task<BoundedHttpTextResult> ReadHttpContentAsync(
        HttpResponseMessage response,
        int maxBodyBytes,
        int deadlineMs,
        CancellationToken cancellationToken)
    {
        if (response == null)
        {
            throw new ArgumentNullException("response");
        }

        ValidateLimits(maxBodyBytes, deadlineMs);
        long contentLength = response.Content == null || !response.Content.Headers.ContentLength.HasValue
            ? -1L
            : response.Content.Headers.ContentLength.Value;
        string contentType = response.Content == null || response.Content.Headers.ContentType == null
            ? string.Empty
            : response.Content.Headers.ContentType.ToString();
        int statusCode = (int)response.StatusCode;
        if (contentLength > maxBodyBytes)
        {
            return new BoundedHttpTextResult
            {
                Success = false,
                StatusCode = statusCode,
                ContentType = contentType,
                Content = string.Empty,
                Bytes = 0,
                ErrorCode = "BODY_TOO_LARGE"
            };
        }

        if (response.Content == null)
        {
            return new BoundedHttpTextResult
            {
                Success = statusCode >= 200 && statusCode < 300,
                StatusCode = statusCode,
                ContentType = contentType,
                Content = string.Empty,
                Bytes = 0,
                ErrorCode = statusCode >= 200 && statusCode < 300 ? string.Empty : "HTTP_STATUS"
            };
        }

        using (CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            deadline.CancelAfter(deadlineMs);
            try
            {
                using (Stream stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                {
                    BoundedHttpTextResult result = await ReadBodyAsync(
                        stream,
                        contentLength,
                        contentType,
                        maxBodyBytes,
                        deadlineMs,
                        deadline.Token).ConfigureAwait(false);
                    result.StatusCode = statusCode;
                    if (result.ErrorCode.Length == 0 && (statusCode < 200 || statusCode >= 300))
                    {
                        result.Success = false;
                        result.ErrorCode = "HTTP_STATUS";
                    }

                    return result;
                }
            }
            catch (OperationCanceledException)
            {
                return new BoundedHttpTextResult
                {
                    Success = false,
                    StatusCode = statusCode,
                    ContentType = contentType,
                    Content = string.Empty,
                    Bytes = 0,
                    ErrorCode = cancellationToken.IsCancellationRequested ? "CANCELLED" : "BODY_DEADLINE"
                };
            }
        }
    }

    internal static void RunSelfTest()
    {
        AssertBody(new byte[] { 0x41, 0x42, 0x43, 0x44 }, -1, 4, 1000, true, string.Empty, "ABCD");
        AssertBody(new byte[] { 0x41, 0x42, 0x43, 0x44 }, 1, 3, 1000, false, "BODY_TOO_LARGE", string.Empty);
        AssertBody(new byte[] { 0x41, 0x42, 0x43, 0x44 }, 4, 4, 1000, true, string.Empty, "ABCD");
        AssertBody(new byte[] { 0x41, 0x42, 0x43, 0x44, 0x45 }, -1, 4, 1000, false, "BODY_TOO_LARGE", string.Empty);
        AssertBody(new byte[] { 0xC3, 0x28 }, -1, 8, 1000, false, "BODY_ENCODING", string.Empty);

        // Execute clamps request.Timeout to deadlineMs, so a Timeout status and the abort timer are
        // two reports of the same deadline and must classify alike -- otherwise the same stalled
        // peer yields BODY_DEADLINE or NETWORK depending on which one the scheduler ran first.
        AssertClassification(WebExceptionStatus.Timeout, false, false, "BODY_DEADLINE");
        AssertClassification(WebExceptionStatus.Timeout, false, true, "BODY_DEADLINE");
        AssertClassification(WebExceptionStatus.ConnectionClosed, false, true, "BODY_DEADLINE");
        AssertClassification(WebExceptionStatus.ConnectionClosed, false, false, "NETWORK");
        AssertClassification(WebExceptionStatus.Timeout, true, false, "CANCELLED");
        AssertClassification(WebExceptionStatus.ConnectionClosed, true, true, "CANCELLED");
        AssertClassification(
            new WebException(
                "self-test",
                new SocketException((int)SocketError.TimedOut),
                WebExceptionStatus.ReceiveFailure,
                null),
            false,
            false,
            "BODY_DEADLINE");

        // ReadBody arms stream.ReadTimeout from the same deadline, so its expiry must classify as
        // the deadline whether or not the abort timer has run yet, while a non-timeout read failure
        // stays BODY_IO. Both are asserted on the exception alone: no timer decides the outcome.
        AssertIoClassification(TimedOutSocketIoFailure(), false, "BODY_DEADLINE");
        AssertIoClassification(new IOException("self-test", new TimeoutException("self-test")), false, "BODY_DEADLINE");
        AssertIoClassification(
            new IOException("self-test", new WebException("self-test", WebExceptionStatus.Timeout)),
            false,
            "BODY_DEADLINE");
        AssertIoClassification(
            new IOException(
                "self-test",
                new WebException(
                    "self-test",
                    new SocketException((int)SocketError.TimedOut),
                    WebExceptionStatus.ReceiveFailure,
                    null)),
            false,
            "BODY_DEADLINE");
        AssertIoClassification(
            new IOException("self-test", new SocketException((int)SocketError.ConnectionReset)),
            false,
            "BODY_IO");
        AssertIoClassification(new IOException("self-test"), false, "BODY_IO");
        AssertIoClassification(new IOException("self-test"), true, "BODY_DEADLINE");

        // Same contract through ReadBody itself: a read that times out well inside the deadline is
        // still the deadline, a genuine transport fault at the same instant is still BODY_IO, and
        // the read timeout handed to the stream stays inside the deadline budget.
        AssertReadFailure(TimedOutSocketIoFailure(), 1000, "BODY_DEADLINE");
        AssertReadFailure(new IOException("self-test", new SocketException((int)SocketError.ConnectionAborted)), 1000, "BODY_IO");

        using (SlowTestStream slow = new SlowTestStream(Encoding.UTF8.GetBytes("slow"), 35))
        {
            BoundedHttpTextResult deadline = ReadBody(
                slow,
                -1,
                "text/plain; charset=utf-8",
                16,
                10,
                CancellationToken.None);
            if (deadline.Success || !string.Equals(deadline.ErrorCode, "BODY_DEADLINE", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("Bounded HTTP reader deadline self-test failed.");
            }
        }

        using (CancellationTokenSource cancelled = new CancellationTokenSource())
        using (MemoryStream stream = new MemoryStream(Encoding.UTF8.GetBytes("cancel")))
        {
            cancelled.Cancel();
            BoundedHttpTextResult result = ReadBody(
                stream,
                -1,
                "text/plain",
                16,
                1000,
                cancelled.Token);
            if (result.Success || !string.Equals(result.ErrorCode, "CANCELLED", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("Bounded HTTP reader cancellation self-test failed.");
            }
        }
    }

    private static void AssertClassification(
        WebExceptionStatus status,
        bool cancelled,
        bool deadlineExpired,
        string expected)
    {
        AssertClassification(new WebException("self-test", status), cancelled, deadlineExpired, expected);
    }

    private static void AssertClassification(
        WebException exception,
        bool cancelled,
        bool deadlineExpired,
        string expected)
    {
        string actual = ClassifyRequestFailure(exception, cancelled, deadlineExpired);
        if (!string.Equals(actual, expected, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "Bounded HTTP reader failure-classification self-test failed: " +
                exception.Status + " -> " + actual);
        }
    }

    private static void AssertIoClassification(IOException exception, bool deadlineReached, string expected)
    {
        string actual = ClassifyIoFailure(exception, deadlineReached);
        if (!string.Equals(actual, expected, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "Bounded HTTP reader read-failure-classification self-test failed: " +
                DescribeFailure(exception) + " -> " + actual);
        }
    }

    private static void AssertReadFailure(IOException fault, int deadlineMs, string expected)
    {
        using (FaultingTestStream stream = new FaultingTestStream(fault))
        {
            BoundedHttpTextResult result = ReadBody(
                stream,
                -1,
                "text/plain; charset=utf-8",
                16,
                deadlineMs,
                CancellationToken.None);
            if (result.Success || !string.Equals(result.ErrorCode, expected, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    "Bounded HTTP reader read-failure self-test failed: " +
                    DescribeFailure(fault) + " -> " + result.ErrorCode);
            }

            // The armed read timeout must be the deadline's own budget; anything outside that range
            // would mean the body read no longer shares the deadline this classification assumes.
            if (stream.AssignedReadTimeout <= 0 || stream.AssignedReadTimeout > deadlineMs)
            {
                throw new InvalidOperationException(
                    "Bounded HTTP reader read-timeout self-test failed: " + stream.AssignedReadTimeout);
            }
        }
    }

    private static string DescribeFailure(Exception exception)
    {
        Exception inner = exception == null ? null : exception.InnerException;
        return inner == null ? "IOException" : "IOException/" + inner.GetType().Name;
    }

    private static IOException TimedOutSocketIoFailure()
    {
        return new IOException("self-test", new SocketException((int)SocketError.TimedOut));
    }

    private static BoundedHttpTextResult ReadResponseBody(
        HttpWebResponse response,
        int maxBodyBytes,
        int deadlineMs,
        CancellationToken cancellationToken)
    {
        string contentType = response.ContentType ?? string.Empty;
        if (response.ContentLength > maxBodyBytes)
        {
            return new BoundedHttpTextResult
            {
                Success = false,
                StatusCode = (int)response.StatusCode,
                ContentType = contentType,
                Content = string.Empty,
                Bytes = 0,
                ErrorCode = "BODY_TOO_LARGE"
            };
        }

        using (Stream stream = response.GetResponseStream())
        {
            if (stream == null)
            {
                return new BoundedHttpTextResult
                {
                    Success = true,
                    StatusCode = (int)response.StatusCode,
                    ContentType = contentType,
                    Content = string.Empty,
                    Bytes = 0,
                    ErrorCode = string.Empty
                };
            }

            return ReadBody(
                stream,
                response.ContentLength,
                contentType,
                maxBodyBytes,
                deadlineMs,
                cancellationToken);
        }
    }

    private static BoundedHttpTextResult ReadBody(
        Stream stream,
        long contentLength,
        string contentType,
        int maxBodyBytes,
        int deadlineMs,
        CancellationToken cancellationToken)
    {
        if (contentLength > maxBodyBytes)
        {
            return Failure("BODY_TOO_LARGE");
        }

        Stopwatch stopwatch = Stopwatch.StartNew();
        using (MemoryStream body = new MemoryStream(Math.Min(maxBodyBytes, 16 * 1024)))
        {
            byte[] buffer = new byte[8192];
            while (true)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return Failure("CANCELLED");
                }

                int remainingMs = deadlineMs - (int)Math.Min(int.MaxValue, stopwatch.ElapsedMilliseconds);
                if (remainingMs <= 0)
                {
                    return Failure("BODY_DEADLINE");
                }

                if (stream.CanTimeout)
                {
                    stream.ReadTimeout = Math.Max(1, remainingMs);
                }

                int read;
                try
                {
                    read = stream.Read(buffer, 0, Math.Min(buffer.Length, maxBodyBytes - (int)body.Length + 1));
                }
                catch (IOException ex)
                {
                    // The ReadTimeout armed just above is this deadline's remaining budget, so its
                    // expiry is the deadline reported through the transport rather than an unrelated
                    // fault. Classify it here, where the budget is known, instead of letting it reach
                    // Execute's handler, which can only see whether the abort timer has already run.
                    return Failure(ClassifyIoFailure(ex, stopwatch.ElapsedMilliseconds >= deadlineMs));
                }

                if (stopwatch.ElapsedMilliseconds >= deadlineMs)
                {
                    return Failure("BODY_DEADLINE");
                }

                if (read <= 0)
                {
                    break;
                }

                if (body.Length + read > maxBodyBytes)
                {
                    return Failure("BODY_TOO_LARGE");
                }

                body.Write(buffer, 0, read);
            }

            return Decode(body.ToArray(), contentType);
        }
    }

    private static async Task<BoundedHttpTextResult> ReadBodyAsync(
        Stream stream,
        long contentLength,
        string contentType,
        int maxBodyBytes,
        int deadlineMs,
        CancellationToken cancellationToken)
    {
        if (contentLength > maxBodyBytes)
        {
            return Failure("BODY_TOO_LARGE");
        }

        Stopwatch stopwatch = Stopwatch.StartNew();
        using (MemoryStream body = new MemoryStream(Math.Min(maxBodyBytes, 16 * 1024)))
        {
            byte[] buffer = new byte[8192];
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (stopwatch.ElapsedMilliseconds >= deadlineMs)
                {
                    return Failure("BODY_DEADLINE");
                }

                int read = await stream.ReadAsync(
                    buffer,
                    0,
                    Math.Min(buffer.Length, maxBodyBytes - (int)body.Length + 1),
                    cancellationToken).ConfigureAwait(false);
                if (read <= 0)
                {
                    break;
                }

                if (body.Length + read > maxBodyBytes)
                {
                    return Failure("BODY_TOO_LARGE");
                }

                body.Write(buffer, 0, read);
            }

            return Decode(body.ToArray(), contentType);
        }
    }

    private static BoundedHttpTextResult Decode(byte[] bytes, string contentType)
    {
        try
        {
            string content = StrictUtf8.GetString(bytes ?? new byte[0]);
            return new BoundedHttpTextResult
            {
                Success = true,
                StatusCode = 0,
                ContentType = contentType ?? string.Empty,
                Content = content,
                Bytes = bytes == null ? 0 : bytes.Length,
                ErrorCode = string.Empty
            };
        }
        catch (DecoderFallbackException)
        {
            return Failure("BODY_ENCODING");
        }
    }

    private static void AssertBody(
        byte[] bytes,
        long contentLength,
        int maxBytes,
        int deadlineMs,
        bool expectedSuccess,
        string expectedError,
        string expectedContent)
    {
        using (MemoryStream stream = new MemoryStream(bytes))
        {
            BoundedHttpTextResult result = ReadBody(
                stream,
                contentLength,
                "text/plain; charset=utf-8",
                maxBytes,
                deadlineMs,
                CancellationToken.None);
            if (result.Success != expectedSuccess ||
                !string.Equals(result.ErrorCode, expectedError, StringComparison.Ordinal) ||
                (expectedSuccess && !string.Equals(result.Content, expectedContent, StringComparison.Ordinal)))
            {
                throw new InvalidOperationException("Bounded HTTP reader body-limit self-test failed.");
            }
        }
    }

    // Execute clamps request.Timeout and ReadWriteTimeout to deadlineMs, so HttpWebRequest's own
    // timeout and the abort timer both expire at that same deadline and race each other. Only the
    // timer sets deadlineTriggered, so a Timeout status has to classify as the deadline as well:
    // otherwise one stalled peer reports BODY_DEADLINE or NETWORK depending on which mechanism the
    // scheduler happened to run first.
    private static string ClassifyRequestFailure(WebException exception, bool cancelled, bool deadlineExpired)
    {
        if (cancelled)
        {
            return "CANCELLED";
        }

        if (deadlineExpired || IsTimeoutFailure(exception))
        {
            return "BODY_DEADLINE";
        }

        return "NETWORK";
    }

    // ReadBody arms stream.ReadTimeout from the remaining budget of the same deadline, so a read
    // that times out is this code's own deadline surfacing through the transport instead of through
    // the abort timer -- the same race as the request path above, since only the timer callback sets
    // deadlineTriggered. Classifying a timeout as the deadline regardless of the flag keeps one
    // stalled body from reporting BODY_DEADLINE or BODY_IO by scheduling luck, and leaves BODY_IO
    // for genuine transport faults (reset, abort, closed connection) that are not timeouts.
    private static string ClassifyIoFailure(Exception exception, bool deadlineReached)
    {
        if (deadlineReached || IsTimeoutFailure(exception))
        {
            return "BODY_DEADLINE";
        }

        return "BODY_IO";
    }

    // A timeout does not reach us as one exception type: .NET Framework reports a stream read
    // timeout as IOException wrapping the WSAETIMEDOUT SocketException, and ConnectStream can wrap
    // that in a WebException first, so the whole chain is inspected rather than just the outermost
    // exception. The depth bound keeps a malformed or self-referencing chain from looping.
    private static bool IsTimeoutFailure(Exception exception)
    {
        for (int depth = 0; exception != null && depth < 8; depth++)
        {
            if (exception is TimeoutException)
            {
                return true;
            }

            SocketException socket = exception as SocketException;
            if (socket != null && socket.SocketErrorCode == SocketError.TimedOut)
            {
                return true;
            }

            WebException web = exception as WebException;
            if (web != null && web.Status == WebExceptionStatus.Timeout)
            {
                return true;
            }

            exception = exception.InnerException;
        }

        return false;
    }

    private static int ClampTimeout(int current, int deadlineMs)
    {
        return current <= 0 ? deadlineMs : Math.Min(current, deadlineMs);
    }

    private static void ValidateLimits(int maxBodyBytes, int deadlineMs)
    {
        if (maxBodyBytes <= 0)
        {
            throw new ArgumentOutOfRangeException("maxBodyBytes");
        }

        if (deadlineMs <= 0)
        {
            throw new ArgumentOutOfRangeException("deadlineMs");
        }
    }

    private static BoundedHttpTextResult Failure(string errorCode)
    {
        return new BoundedHttpTextResult
        {
            Success = false,
            StatusCode = 0,
            ContentType = string.Empty,
            Content = string.Empty,
            Bytes = 0,
            ErrorCode = errorCode ?? string.Empty
        };
    }

    // Reports CanTimeout like a real network stream so ReadBody arms its read timeout, then fails
    // the read with a caller-supplied IOException. The fault is raised immediately, so the expected
    // classification never depends on wall-clock timing or on which of two timers fires first.
    private sealed class FaultingTestStream : MemoryStream
    {
        private readonly IOException fault;
        private int readTimeout = -1;

        public FaultingTestStream(IOException fault)
            : base(new byte[0])
        {
            this.fault = fault;
        }

        public int AssignedReadTimeout
        {
            get { return this.readTimeout; }
        }

        public override bool CanTimeout
        {
            get { return true; }
        }

        public override int ReadTimeout
        {
            get { return this.readTimeout; }
            set { this.readTimeout = value; }
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            throw this.fault;
        }
    }

    private sealed class SlowTestStream : MemoryStream
    {
        private readonly int delayMs;

        public SlowTestStream(byte[] buffer, int delayMs)
            : base(buffer)
        {
            this.delayMs = delayMs;
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            Thread.Sleep(this.delayMs);
            return base.Read(buffer, offset, count);
        }
    }
}
