using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace Oxide.Core.Logging
{
    /// <summary>
    /// Represents a logger that processes messages on a worker thread
    /// </summary>
    public abstract class ThreadedLogger : Logger
    {
        private const int MaxPendingMessages = 10000;
        private const int RetryDelayMilliseconds = 1000;
        private const string DroppedFormat = "{0} log lines were dropped while the log file could not be written";

        // Sync mechanisms
        private AutoResetEvent waitevent;
        private bool exit;
        private object syncroot;

        // The worker thread
        private Thread workerthread;

        private readonly List<LogMessage> pending = new List<LogMessage>();
        private int dropped;
        private int droppedInBatch;
        private bool failing;

        /// <summary>
        /// Initializes a new instance of the ThreadedLogger class
        /// </summary>
        public ThreadedLogger() : base(false)
        {
            // Initialize
            waitevent = new AutoResetEvent(false);
            exit = false;
            syncroot = new object();

            // Create the thread
            workerthread = new Thread(Worker) { IsBackground = true };
            workerthread.Start();
        }

        ~ThreadedLogger()
        {
            OnRemoved();
        }

        public override void OnRemoved()
        {
            if (exit)
            {
                return;
            }

            exit = true;
            waitevent.Set();
            workerthread.Join();
        }

        /// <summary>
        /// Writes a message to the current logfile
        /// </summary>
        /// <param name="msg"></param>
        internal override void Write(LogMessage msg)
        {
            lock (syncroot)
            {
                base.Write(msg);
            }

            waitevent.Set();
        }

        /// <summary>
        /// Begins a batch process operation
        /// </summary>
        protected abstract void BeginBatchProcess();

        /// <summary>
        /// Finishes a batch process operation
        /// </summary>
        protected abstract void FinishBatchProcess();

        /// <summary>
        /// The worker thread
        /// </summary>
        private void Worker()
        {
            bool stop;
            do
            {
                if (pending.Count == 0)
                {
                    waitevent.WaitOne();
                }

                stop = exit;
                TakeQueuedMessages();
                if (pending.Count > 0 && !TryWritePending())
                {
                    WaitBeforeRetry();
                }
            }
            while (!stop);
        }

        private void TakeQueuedMessages()
        {
            lock (syncroot)
            {
                while (MessageQueue.Count > 0)
                {
                    pending.Add(MessageQueue.Dequeue());
                }
            }

            if (failing && pending.Count > MaxPendingMessages)
            {
                int excess = pending.Count - MaxPendingMessages;
                pending.RemoveRange(0, excess);
                dropped += excess;
            }
        }

        private bool TryWritePending()
        {
            int written = 0;
            bool batchClosed = false;
            try
            {
                BeginBatchProcess();
                try
                {
                    if (dropped > 0)
                    {
                        ProcessMessage(CreateLogMessage(LogType.Warning, DroppedFormat, dropped));
                        droppedInBatch += dropped;
                        dropped = 0;
                    }

                    for (; written < pending.Count; written++)
                    {
                        ProcessMessage(pending[written]);
                    }
                }
                finally
                {
                    FinishBatchProcess();
                    batchClosed = true;
                }

                pending.Clear();
                failing = false;
                if (droppedInBatch > 0)
                {
                    Report(DroppedFormat, droppedInBatch);
                    droppedInBatch = 0;
                }

                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                if (batchClosed)
                {
                    pending.RemoveRange(0, written);
                }
                else
                {
                    dropped += droppedInBatch;
                    droppedInBatch = 0;
                }

                if (!failing)
                {
                    failing = true;
                    Report("{0}: the log file could not be written, lines are kept and retried ({1})", GetType().Name, ex.Message);
                }

                return false;
            }
        }

        private void WaitBeforeRetry()
        {
            Stopwatch pause = Stopwatch.StartNew();
            while (!exit && pause.ElapsedMilliseconds < RetryDelayMilliseconds)
            {
                waitevent.WaitOne(Math.Max(1, RetryDelayMilliseconds - (int)pause.ElapsedMilliseconds));
            }

            waitevent.Set();
        }

        private static void Report(string format, params object[] args)
        {
            try
            {
                Interface.Oxide?.LogWarning(format, args);
            }
            catch (Exception)
            {
            }
        }
    }
}
