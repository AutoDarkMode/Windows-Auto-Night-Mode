#region copyright
//  Copyright (C) 2022 Auto Dark Mode
//
//  This program is free software: you can redistribute it and/or modify
//  it under the terms of the GNU General Public License as published by
//  the Free Software Foundation, either version 3 of the License, or
//  (at your option) any later version.
//
//  This program is distributed in the hope that it will be useful,
//  but WITHOUT ANY WARRANTY; without even the implied warranty of
//  MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
//  GNU General Public License for more details.
//
//  You should have received a copy of the GNU General Public License
//  along with this program.  If not, see <https://www.gnu.org/licenses/>.
#endregion
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AutoDarkModeSvc.Communication;

class AsyncPipeServer : IMessageServer
{
    private static readonly NLog.Logger Logger = NLog.LogManager.GetCurrentClassLogger();
    private CancellationTokenSource WorkerTokenSource { get; set; } = new();
    private Service Service { get; }
    private int WorkerCount { get; set; }
    private int availableWorkers;
    public int AvailableWorkers { get => Volatile.Read(ref availableWorkers); }
    private BlockingCollection<Action> Workers { get; } = new();
    private Task ConnectionHandler { get; set; }
    private readonly int streamTimeout;
    private readonly int abnormalWorkerCount = 2;
    private bool disposed = false;
    private int consecutiveFailures;
    private const int backOffBaseMs = 250;
    private const int backOffMaxMs = 30000;
    private const int backOffQuietThreshold = 5;

    public AsyncPipeServer(Service service, int numWorkers, int streamTimeout = 5000)
    {
        WorkerCount = numWorkers;
        Service = service;
        this.streamTimeout = streamTimeout;
    }
    public void Start()
    {
        if (disposed)
        {
            Logger.Error("cannot start async pipe server as it has already been disposed");
            throw (new ObjectDisposedException(GetType().Name));
        }
        Loop();
    }
    public void Dispose()
    {
        Workers.CompleteAdding();
        WorkerTokenSource.Cancel();
        if (ConnectionHandler != null)
        {
            ConnectionHandler.Wait();
        }
        WorkerTokenSource.Dispose();
        Logger.Debug("npipe server stopped");
        disposed = true;
    }

    private void Loop()
    {
        ConnectionHandler = Task.Run(() =>
        {
            bool notify = false;
            bool allowNotify = false;
            Logger.Info($"started npipe server with {WorkerCount} worker{(WorkerCount == 1 ? "" : "s")} (single in, multi out), " +
                $"request: {Address.PipePrefix + Address.PipeRequest}");
            try
            {
                for (int i = 0; i < WorkerCount; i++)
                {
                    Workers.Add(HandleClient);
                }
            }
            catch (Exception ex)
            {
                Logger.Fatal(ex, "could not instantiate workers");
                Service.RequestExit(this, EventArgs.Empty);
            }

            // send workers to work whenever they are not blocking
            while (Workers.TryTake(out Action a, -1))
            {
                try
                {
                    if (AvailableWorkers == 0 && !notify && allowNotify)
                    {
                        Logger.Warn($"request load saturates worker count ({WorkerCount})");
                        notify = true;
                    }
                    else if (AvailableWorkers > 0 && notify && allowNotify)
                    {
                        Logger.Info($"request load returned to normal");
                        notify = false;
                    }

                    Interlocked.Increment(ref availableWorkers);

                    if (AvailableWorkers == WorkerCount)
                    {
                        allowNotify = true;
                        notify = false;
                    }

                    a.Invoke();
                }
                catch (Exception ex)
                {
                    Logger.Error(ex, "error in request worker:");
                }
            }
        });
    }

    private async void HandleClient()
    {
        (string msg, string responderPipeId, bool failed) = await HandleRequest();
        // if no string was received, add the worker back to the pool
        if (msg == null)
        {
            // a failed request must not hand the worker back immediately,
            // otherwise a persistent failure turns into a tight loop that floods service.log
            if (failed) await BackOff();
            TryAddWorker();
            return;
        }
        ResetBackOff();
        if (responderPipeId == "")
        {
            HandleResponse(msg, responderPipeId);
        }
        else
        {
            HandleResponse(msg, $"_{responderPipeId}");
        }
    }

    /// <summary>
    /// Delays the calling worker after a failed request. The delay doubles with each consecutive failure across all workers,
    /// starting at <see cref="backOffBaseMs"/> and capped at <see cref="backOffMaxMs"/>.
    /// </summary>
    private async Task BackOff()
    {
        int failures = Interlocked.Increment(ref consecutiveFailures);
        int exponent = Math.Min(failures - 1, 16);
        int delay = (int)Math.Min(backOffMaxMs, (long)backOffBaseMs << exponent);
        if (failures == backOffQuietThreshold)
        {
            Logger.Warn($"npipe server failed {failures} requests in a row, backing off up to {backOffMaxMs / 1000}s between attempts and logging further failures at debug level");
        }
        Logger.Debug($"backing off npipe worker for {delay}ms after {failures} consecutive failures");
        try
        {
            await Task.Delay(delay, WorkerTokenSource.Token);
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
    }

    private void ResetBackOff()
    {
        int failures = Interlocked.Exchange(ref consecutiveFailures, 0);
        if (failures >= backOffQuietThreshold)
        {
            Logger.Info($"npipe server recovered after {failures} consecutive failed requests");
        }
    }

    /// <summary>
    /// Logs a request failure at the given level, or at debug level once the server is backing off,
    /// so a persistent failure doesn't write the same line over and over.
    /// </summary>
    private void LogRequestFailure(NLog.LogLevel level, Exception ex, string message)
    {
        if (Volatile.Read(ref consecutiveFailures) >= backOffQuietThreshold) level = NLog.LogLevel.Debug;
        Logger.Log(level, ex, message);
    }

    private async Task<(string Msg, string ResponderPipeId, bool Failed)> HandleRequest()
    {
        bool highLoad = false;
        string msg = null;
        string responderPipeId = "";
        try
        {
            // this stream is the main requester loop and should only be cancelled from the outside if the server is stopped
            using NamedPipeServerStream requestPipe = new(Address.PipePrefix + Address.PipeRequest, PipeDirection.InOut, WorkerCount, PipeTransmissionMode.Message, PipeOptions.Asynchronous);
            await requestPipe.WaitForConnectionAsync(WorkerTokenSource.Token);
            Interlocked.Decrement(ref availableWorkers);
            if (AvailableWorkers == 0)
            {
                Logger.Debug($"client connected, worker pool exhausted");
                highLoad = true;
            }
            else if (AvailableWorkers <= abnormalWorkerCount)
            {
                Logger.Debug($"client connected (high load), available workers: {availableWorkers}");
                highLoad = true;
            }
            else
            {
                Logger.Trace($"client connected, available workers: {availableWorkers}");
            }

            // a read operation must be completed within streamTimeout, otherwise the pipe connection will be closed server-side to avoid infinite hanging
            // this is especially important if a client connects, and never writes anything to the stream, this would block a worker until the client terminates
            using CancellationTokenSource readTimeoutTokenSource = new();
            Task timeoutMonitor = new TimeoutEventWrapper(requestPipe, readTimeoutTokenSource.Token).Monitor();
            readTimeoutTokenSource.CancelAfter(streamTimeout);
            try
            {
                if (!requestPipe.CanRead)
                {
                    LogRequestFailure(NLog.LogLevel.Warn, null, "request pipe is not readable");
                    return (null, responderPipeId, true);
                }

                using StreamReader sr = new(requestPipe);

                // read two lines, the message and the output pipe address
                if (requestPipe.IsConnected) msg = sr.ReadLine();
                if (requestPipe.IsConnected) responderPipeId = sr.ReadLine() ?? "";
                if (msg == null)
                {
                    LogRequestFailure(NLog.LogLevel.Warn, null, "no message received within request window");
                    return (null, responderPipeId, true);
                }

                if (highLoad)
                {
                    Logger.Debug("received message: {0}, requested response channel: {1}", msg, responderPipeId == "" ? "root" : responderPipeId);
                }
                else
                {
                    Logger.Trace("received message: {0}, requested response channel: {1}", msg, responderPipeId == "" ? "root" : responderPipeId);
                }
            }
            finally
            {
                // stop the timeout monitor on every exit path and wait until it has finished,
                // so it never outlives the pipe and token source it uses
                readTimeoutTokenSource.Cancel();
                await timeoutMonitor;
            }
        }
        catch (OperationCanceledException)
        {
            // the server is shutting down
            return (null, responderPipeId, false);
        }
        catch (IOException ex)
        {
            LogRequestFailure(NLog.LogLevel.Warn, null, "request pipe was closed prematurely");
            Logger.Debug(ex, "exception:");
            return (null, responderPipeId, true);
        }
        catch (UnauthorizedAccessException ex)
        {
            LogRequestFailure(NLog.LogLevel.Error, ex, "system permission missing to create request pipe, attempting to reinstantiate worker:");
            return (null, responderPipeId, true);
        }
        catch (Exception ex)
        {
            LogRequestFailure(NLog.LogLevel.Error, ex, "error in npipe server request:");
            return (null, responderPipeId, true);
        }
        return (msg, responderPipeId, false);
    }

    private async void HandleResponse(string msg, string responderPipeId)
    {
        // for the response timeout, we don't want to wait forever, so it also adheres to streamTimeout
        using CancellationTokenSource connectTimeoutTokenSource = new();
        try
        {
            connectTimeoutTokenSource.CancelAfter(streamTimeout);
            using NamedPipeServerStream responsePipe = new(Address.PipePrefix + Address.PipeResponse + $"{responderPipeId}", PipeDirection.InOut, 1, PipeTransmissionMode.Message, PipeOptions.Asynchronous);
            await responsePipe.WaitForConnectionAsync(connectTimeoutTokenSource.Token);

            string response = "";

            DateTime start = DateTime.Now;
            MessageParser.Parse(new List<string>() { msg }, (message) =>
            {
                response = message;
            }, Service);

            DateTime end = DateTime.Now;
            TimeSpan elapsed = end - start;
            if (elapsed.TotalSeconds > 7)
            {
                Logger.Warn($"processing message: {msg} took longer than expected ({Math.Round(elapsed.TotalSeconds, 2)} seconds), requested response channel: {responderPipeId}");
            }

            try
            {
                // exppect pipe data to be consumed within the streamTimeout timeframe
                // if not cancel the write operation
                using CancellationTokenSource writeTimeoutTokenSource = new();
                writeTimeoutTokenSource.CancelAfter(streamTimeout);
                StreamWriter sw = new(responsePipe)
                { AutoFlush = true };
                using (sw)
                {
                    StringBuilder builder = new(response);
                    await sw.WriteAsync(builder, writeTimeoutTokenSource.Token);
                }
            }
            catch (OperationCanceledException)
            {
                Logger.Warn("no client available to consume data within response window");
            }
        }
        catch (OperationCanceledException)
        {
            Logger.Warn("no client waiting for response, processing request anyway");
            MessageParser.Parse(new List<string>() { msg }, (message) => { }, Service);
        }
        catch (IOException ex)
        {
            Logger.Warn("response pipe was closed prematurely");
            Logger.Debug(ex, "exception:");
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "error in npipe server:");
        }

        TryAddWorker();
    }

    private void TryAddWorker()
    {
        try
        {
            if (!Workers.IsAddingCompleted) Workers.Add(HandleClient);
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "permanently lost worker due to error:");
        }
    }
}



internal class TimeoutEventWrapper
{
    private static readonly NLog.Logger Logger = NLog.LogManager.GetCurrentClassLogger();
    private readonly NamedPipeServerStream stream;
    private readonly CancellationToken token;
    public TimeoutEventWrapper(NamedPipeServerStream stream, CancellationToken token)
    {
        this.stream = stream;
        this.token = token;
    }

    public async Task Monitor()
    {
        try
        {
            await Task.Delay(-1, token);
        }
        catch (TaskCanceledException)
        {
            if (stream.IsConnected)
            {
                stream.Disconnect();
            }
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "error while monitoring stream timeout:");
        }
    }

}
