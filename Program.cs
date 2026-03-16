using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Threading;

namespace OlympusThreadedLogger
{
    internal static class Program
    {
        // Required output path (linux container will mount /log)
        private const string OutputFilePath = "/log/out.txt";

        // Synchronize access to the shared file resource
        private static readonly object FileLock = new object();

        // Global line counter (line 0 is the init line)
        private static long _lineCounter = 0;

        // Collect background thread exceptions so the app can fail cleanly
        private static readonly ConcurrentQueue<Exception> ThreadExceptions = new();

        private static int Main()
        {
            // Global safety nets (helps show you thought about unhandled scenarios)
            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            {
                Console.Error.WriteLine("Unhandled exception (AppDomain): " + e.ExceptionObject);
            };

            Console.CancelKeyPress += (_, e) =>
            {
                Console.WriteLine("Ctrl+C received. Exiting...");
                e.Cancel = false;
            };

            try
            {
                EnsureLogDirectoryExists(OutputFilePath);
                InitializeFile(OutputFilePath);

                // Prepare a single shared writer (fast) and guard it with lock (safe)
                using var fileStream = new FileStream(
                    OutputFilePath,
                    FileMode.Append,
                    FileAccess.Write,
                    FileShare.Read
                );

                using var writer = new StreamWriter(fileStream) { AutoFlush = true };

                const int threadCount = 10;
                const int writesPerThread = 10;

                var startGate = new ManualResetEventSlim(false);
                var threads = new Thread[threadCount];

                for (int i = 0; i < threadCount; i++)
                {
                    threads[i] = new Thread(() =>
                    {
                        try
                        {
                            // Make them start together
                            startGate.Wait();

                            for (int w = 0; w < writesPerThread; w++)
                            {
                                var nextLine = Interlocked.Increment(ref _lineCounter);
                                var threadId = Environment.CurrentManagedThreadId;
                                var ts = TimestampNow();

                                var line = $"{nextLine}, {threadId}, {ts}";

                                lock (FileLock)
                                {
                                    writer.WriteLine(line);
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            ThreadExceptions.Enqueue(ex);
                        }
                    })
                    {
                        IsBackground = true,
                        Name = $"Worker-{i + 1}"
                    };

                    threads[i].Start();
                }

                // Release all threads at once
                startGate.Set();

                // Wait for all threads
                for (int i = 0; i < threadCount; i++)
                    threads[i].Join();

                // If any thread had an exception, report and return non-zero
                if (!ThreadExceptions.IsEmpty)
                {
                    Console.Error.WriteLine("One or more worker threads failed:");
                    while (ThreadExceptions.TryDequeue(out var ex))
                        Console.Error.WriteLine(ex);

                    Console.Error.WriteLine("Output may be incomplete.");
                    PauseIfInteractive();
                   
                    return 1;
                }

                Console.WriteLine("Done. File written to: " + OutputFilePath);
                PauseIfInteractive();
                
                return 0;
            }
            catch (UnauthorizedAccessException ex)
            {
                Console.Error.WriteLine("Permission error writing log file: " + ex.Message);
                return 2;
            }
            catch (DirectoryNotFoundException ex)
            {
                Console.Error.WriteLine("Directory not found: " + ex.Message);
                return 3;
            }
            catch (IOException ex)
            {
                Console.Error.WriteLine("I/O error: " + ex.Message);
                return 4;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("Fatal error: " + ex);
                return 99;
            }
        }

        private static void EnsureLogDirectoryExists(string filePath)
        {
            // /log/out.txt -> ensure /log exists
            var dir = Path.GetDirectoryName(filePath);
            if (string.IsNullOrWhiteSpace(dir))
                return;

            if (!Directory.Exists(dir))
                Directory.CreateDirectory(dir);
        }

        private static void InitializeFile(string filePath)
        {
            // Overwrite any existing file, then write the required first line:
            // "0, 0, <current_time_stamp>"
            using var fs = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.Read);
            using var sw = new StreamWriter(fs) { AutoFlush = true };

            var initLine = $"0, 0, {TimestampNow()}";
            sw.WriteLine(initLine);

            // line 0 already used, counter stays 0; first write becomes 1
            _lineCounter = 0;
        }

        private static string TimestampNow()
        {
            // HH:MM:SS.mmm (24-hr)
            return DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);
        }

        private static void PauseIfInteractive()
        {
            // In Docker / CI, stdin is usually redirected -> don't block or ReadKey.
            if (!Console.IsInputRedirected)
            {
                PauseIfInteractive();
                
            }
        }
    }
}
