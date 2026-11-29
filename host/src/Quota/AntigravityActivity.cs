using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace CodexToolsHost.Quota
{
    internal static class AntigravityActivity
    {
        private const int SqliteOk = 0;
        private const int SqliteOpenReadOnly = 1;
        private const int SqliteRow = 100;
        private const string RunningQuery = "SELECT last_modified_time FROM conversation_summaries " +
            "WHERE status='CASCADE_RUN_STATUS_RUNNING' AND killed=0";

        internal static bool IsRunning()
        {
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".gemini", "antigravity", "conversation_summaries.db");
            if (!File.Exists(path)) return false;

            DateTimeOffset? desktopStartedAt = FindDesktopStart();
            return desktopStartedAt.HasValue && HasRunningConversation(path, desktopStartedAt.Value);
        }

        private static DateTimeOffset? FindDesktopStart()
        {
            DateTimeOffset? earliest = null;
            foreach (Process process in Process.GetProcessesByName("Antigravity"))
            {
                using (process)
                {
                    try
                    {
                        var start = new DateTimeOffset(process.StartTime.ToUniversalTime());
                        if (!earliest.HasValue || start < earliest.Value) earliest = start;
                    }
                    catch (InvalidOperationException) { }
                    catch (Win32Exception) { }
                }
            }
            return earliest;
        }

        internal static bool HasRunningConversation(string path, DateTimeOffset desktopStartedAt)
        {
            IntPtr database = IntPtr.Zero;
            IntPtr statement = IntPtr.Zero;
            try
            {
                byte[] filename = Encoding.UTF8.GetBytes(path + "\0");
                if (sqlite3_open_v2(filename, out database, SqliteOpenReadOnly, IntPtr.Zero) != SqliteOk)
                    return false;
                if (sqlite3_prepare_v2(database, RunningQuery, -1, out statement, IntPtr.Zero) != SqliteOk)
                    return false;

                while (sqlite3_step(statement) == SqliteRow)
                {
                    string updated = Marshal.PtrToStringAnsi(sqlite3_column_text(statement, 0));
                    DateTimeOffset lastModified;
                    // Antigravity can keep stale RUNNING rows across desktop restarts.
                    if (DateTimeOffset.TryParse(updated, CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal, out lastModified) && lastModified >= desktopStartedAt)
                        return true;
                }
                return false;
            }
            catch (DllNotFoundException) { return false; }
            catch (EntryPointNotFoundException) { return false; }
            finally
            {
                if (statement != IntPtr.Zero) sqlite3_finalize(statement);
                if (database != IntPtr.Zero) sqlite3_close(database);
            }
        }

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_open_v2(byte[] filename, out IntPtr database, int flags, IntPtr vfs);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi, ExactSpelling = true)]
        private static extern int sqlite3_prepare_v2(IntPtr database, string sql, int bytes,
            out IntPtr statement, IntPtr tail);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_step(IntPtr statement);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr sqlite3_column_text(IntPtr statement, int column);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_finalize(IntPtr statement);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_close(IntPtr database);
    }
}
