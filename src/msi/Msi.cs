// Thin managed wrapper over msi.dll: database, views, records, summary information and file hashes.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace MakeMsi
{
    /// <summary>Thin wrapper over msi.dll (database, views, records, summary information).</summary>
    sealed class Db : IDisposable
    {
        /// <summary>Summary information property type VT_I4 (32-bit integer).</summary>
        public const int VT_I4 = 3;

        /// <summary>Summary information property type VT_LPSTR (string).</summary>
        public const int VT_LPSTR = 30;

        /// <summary>Summary information property type VT_FILETIME (64-bit FILETIME).</summary>
        public const int VT_FILETIME = 64;

        // MsiOpenDatabase "persist" values: the API takes a pointer-sized constant instead of a path
        // (MSIDBOPEN_* in msiquery.h), hence the IntPtr.
        const int MSIDBOPEN_READONLY = 0;
        const int MSIDBOPEN_TRANSACT = 1;
        const int MSIDBOPEN_CREATE = 3;

        // MsiGetSummaryInformation updateCount: maximum number of properties we may set.
        const int SummaryUpdateCount = 20;

        // MSIFILEHASHINFO.dwFileHashInfoSize: sizeof(MSIFILEHASHINFO) = 5 * 4 bytes.
        const int FileHashInfoSize = 20;

        IntPtr _handle;

        /// <summary>Opens or creates a Windows Installer database.</summary>
        /// <param name="path">Path of the .msi file.</param>
        /// <param name="create">True to create a new (transacted) database.</param>
        /// <param name="readOnly">True to open an existing database read-only; ignored when creating.</param>
        public Db(string path, bool create, bool readOnly = false)
        {
            int persist;
            if (create)
            {
                persist = MSIDBOPEN_CREATE;
            }
            else
            {
                persist = readOnly ? MSIDBOPEN_READONLY : MSIDBOPEN_TRANSACT;
            }

            Chk(NativeMethods.MsiOpenDatabase(path, new IntPtr(persist), out _handle), "open " + path);
        }

        /// <summary>Throws when an msi.dll call returned a non-zero error code.</summary>
        /// <param name="rc">Return code of the msi.dll call.</param>
        /// <param name="what">Description used in the exception message.</param>
        public static void Chk(int rc, string what)
        {
            if (rc != 0)
            {
                throw new Exception("msi.dll: " + what + " failed, error " + rc);
            }
        }

        /// <summary>Closes the database handle (uncommitted changes are discarded).</summary>
        public void Dispose()
        {
            if (_handle != IntPtr.Zero)
            {
                NativeMethods.MsiCloseHandle(_handle);
                _handle = IntPtr.Zero;
            }
        }

        /// <summary>Commits pending changes to the database file.</summary>
        public void Commit()
        {
            Chk(NativeMethods.MsiDatabaseCommit(_handle), "commit");
        }

        /// <summary>Executes a SQL statement that returns no rows (CREATE TABLE, ...).</summary>
        /// <param name="sql">The MSI SQL statement.</param>
        public void Exec(string sql)
        {
            IntPtr view;
            Chk(NativeMethods.MsiDatabaseOpenView(_handle, sql, out view), sql);
            try
            {
                Chk(NativeMethods.MsiViewExecute(view, IntPtr.Zero), sql);
            }
            finally
            {
                NativeMethods.MsiViewClose(view);
                NativeMethods.MsiCloseHandle(view);
            }
        }

        /// <summary>
        /// INSERT with ? for each column; null leaves the column NULL, int and string are set as is,
        /// and a <see cref="Stream"/> loads the file into the (OBJECT) column.
        /// </summary>
        /// <param name="table">Table name.</param>
        /// <param name="cols">Column names, in the order of <paramref name="vals"/>.</param>
        /// <param name="vals">Values for the columns.</param>
        public void Insert(string table, string[] cols, params object[] vals)
        {
            StringBuilder sql = new StringBuilder("INSERT INTO `" + table + "` (");
            sql.Append(string.Join(",", Array.ConvertAll(cols, c => "`" + c + "`")));
            sql.Append(") VALUES (");
            sql.Append(string.Join(",", Array.ConvertAll(cols, c => "?")));
            sql.Append(")");

            IntPtr view;
            IntPtr record = NativeMethods.MsiCreateRecord(cols.Length);
            try
            {
                // Record fields are 1-based; a skipped (null) field stays NULL.
                for (int i = 0; i < vals.Length; i++)
                {
                    object value = vals[i];
                    if (value == null)
                    {
                        continue;
                    }

                    if (value is int)
                    {
                        Chk(NativeMethods.MsiRecordSetInteger(record, i + 1, (int)value), "set int");
                    }
                    else if (value is Stream)
                    {
                        Chk(NativeMethods.MsiRecordSetStream(record, i + 1, ((Stream)value).Path), "set stream " + ((Stream)value).Path);
                    }
                    else
                    {
                        Chk(NativeMethods.MsiRecordSetString(record, i + 1, (string)value), "set string");
                    }
                }

                Chk(NativeMethods.MsiDatabaseOpenView(_handle, sql.ToString(), out view), sql.ToString());
                try
                {
                    string shown = string.Join("|", Array.ConvertAll(vals, x => x == null ? "" : x.ToString()));
                    Chk(NativeMethods.MsiViewExecute(view, record), sql + " <- " + shown);
                }
                finally
                {
                    NativeMethods.MsiViewClose(view);
                    NativeMethods.MsiCloseHandle(view);
                }
            }
            finally
            {
                NativeMethods.MsiCloseHandle(record);
            }
        }

        /// <summary>Marks an <see cref="Insert"/> value as a file whose contents go into a stream column.</summary>
        public sealed class Stream
        {
            /// <summary>Path of the file to load.</summary>
            public string Path;

            /// <summary>Creates the marker for the given file.</summary>
            /// <param name="path">Path of the file to load.</param>
            public Stream(string path)
            {
                Path = path;
            }
        }

        /// <summary>Runs a SELECT and returns the rows as strings (NULL = "").</summary>
        /// <param name="sql">The MSI SQL SELECT statement.</param>
        /// <returns>One string array per row, one element per column.</returns>
        public List<string[]> Query(string sql)
        {
            List<string[]> rows = new List<string[]>();
            IntPtr view;
            Chk(NativeMethods.MsiDatabaseOpenView(_handle, sql, out view), sql);
            try
            {
                Chk(NativeMethods.MsiViewExecute(view, IntPtr.Zero), sql);
                IntPtr record;
                while (NativeMethods.MsiViewFetch(view, out record) == 0)
                {
                    int count = NativeMethods.MsiRecordGetFieldCount(record);
                    string[] row = new string[count];
                    for (int i = 1; i <= count; i++)
                    {
                        if (NativeMethods.MsiRecordIsNull(record, i) != 0)
                        {
                            row[i - 1] = "";
                            continue;
                        }

                        // First call with a too small buffer returns the needed length; the second fills it.
                        int length = 0;
                        StringBuilder text = new StringBuilder(1);
                        NativeMethods.MsiRecordGetString(record, i, text, ref length);
                        length++;
                        text = new StringBuilder(length);
                        NativeMethods.MsiRecordGetString(record, i, text, ref length);
                        row[i - 1] = text.ToString();
                    }

                    rows.Add(row);
                    NativeMethods.MsiCloseHandle(record);
                }
            }
            finally
            {
                NativeMethods.MsiViewClose(view);
                NativeMethods.MsiCloseHandle(view);
            }

            return rows;
        }

        /// <summary>Sets summary information properties and persists them.</summary>
        /// <param name="props">Property id (PID_*) to value: int, DateTime (UTC) or string.</param>
        public void Summary(Dictionary<int, object> props)
        {
            IntPtr info;
            Chk(NativeMethods.MsiGetSummaryInformation(_handle, null, SummaryUpdateCount, out info), "summary");
            try
            {
                foreach (KeyValuePair<int, object> prop in props)
                {
                    long fileTime = 0;
                    if (prop.Value is int)
                    {
                        Chk(NativeMethods.MsiSummaryInfoSetProperty(info, prop.Key, VT_I4, (int)prop.Value, ref fileTime, null), "summary " + prop.Key);
                    }
                    else if (prop.Value is DateTime)
                    {
                        fileTime = ((DateTime)prop.Value).ToFileTimeUtc();
                        Chk(NativeMethods.MsiSummaryInfoSetProperty(info, prop.Key, VT_FILETIME, 0, ref fileTime, null), "summary " + prop.Key);
                    }
                    else
                    {
                        Chk(NativeMethods.MsiSummaryInfoSetProperty(info, prop.Key, VT_LPSTR, 0, ref fileTime, (string)prop.Value), "summary " + prop.Key);
                    }
                }

                Chk(NativeMethods.MsiSummaryInfoPersist(info), "persist summary");
            }
            finally
            {
                NativeMethods.MsiCloseHandle(info);
            }
        }

        /// <summary>Computes the MSI file hash (four 32-bit parts) stored in the MsiFileHash table.</summary>
        /// <param name="path">File to hash.</param>
        /// <returns>The four hash parts.</returns>
        public static int[] Hash(string path)
        {
            FileHash hash = new FileHash { Size = FileHashInfoSize };
            Chk(NativeMethods.MsiGetFileHash(path, 0, ref hash), "hash " + path);
            return new[] { hash.D0, hash.D1, hash.D2, hash.D3 };
        }

        /// <summary>MSIFILEHASHINFO.</summary>
        [StructLayout(LayoutKind.Sequential)]
        public struct FileHash
        {
            /// <summary>dwFileHashInfoSize.</summary>
            public int Size;

            /// <summary>dwData[0].</summary>
            public int D0;

            /// <summary>dwData[1].</summary>
            public int D1;

            /// <summary>dwData[2].</summary>
            public int D2;

            /// <summary>dwData[3].</summary>
            public int D3;
        }

        /// <summary>msi.dll P/Invoke declarations.</summary>
        static class NativeMethods
        {
            [DllImport("msi.dll", CharSet = CharSet.Unicode)]
            internal static extern int MsiOpenDatabase(string path, IntPtr persist, out IntPtr handle);

            [DllImport("msi.dll")]
            internal static extern int MsiDatabaseCommit(IntPtr handle);

            [DllImport("msi.dll", CharSet = CharSet.Unicode)]
            internal static extern int MsiDatabaseOpenView(IntPtr handle, string sql, out IntPtr view);

            [DllImport("msi.dll")]
            internal static extern int MsiViewExecute(IntPtr view, IntPtr record);

            [DllImport("msi.dll")]
            internal static extern int MsiViewFetch(IntPtr view, out IntPtr record);

            [DllImport("msi.dll")]
            internal static extern int MsiViewClose(IntPtr view);

            [DllImport("msi.dll")]
            internal static extern int MsiCloseHandle(IntPtr handle);

            [DllImport("msi.dll")]
            internal static extern IntPtr MsiCreateRecord(int fieldCount);

            [DllImport("msi.dll", CharSet = CharSet.Unicode)]
            internal static extern int MsiRecordSetString(IntPtr record, int field, string value);

            [DllImport("msi.dll")]
            internal static extern int MsiRecordSetInteger(IntPtr record, int field, int value);

            [DllImport("msi.dll", CharSet = CharSet.Unicode)]
            internal static extern int MsiRecordSetStream(IntPtr record, int field, string path);

            [DllImport("msi.dll", CharSet = CharSet.Unicode)]
            internal static extern int MsiRecordGetString(IntPtr record, int field, StringBuilder value, ref int length);

            [DllImport("msi.dll")]
            internal static extern int MsiRecordGetInteger(IntPtr record, int field);

            [DllImport("msi.dll")]
            internal static extern int MsiRecordGetFieldCount(IntPtr record);

            [DllImport("msi.dll")]
            internal static extern int MsiRecordIsNull(IntPtr record, int field);

            [DllImport("msi.dll", CharSet = CharSet.Unicode)]
            internal static extern int MsiGetSummaryInformation(IntPtr database, string path, int updateCount, out IntPtr info);

            [DllImport("msi.dll", CharSet = CharSet.Unicode)]
            internal static extern int MsiSummaryInfoSetProperty(IntPtr info, int propertyId, int dataType, int intValue, ref long fileTime, string stringValue);

            [DllImport("msi.dll")]
            internal static extern int MsiSummaryInfoPersist(IntPtr info);

            [DllImport("msi.dll", CharSet = CharSet.Unicode)]
            internal static extern int MsiGetFileHash(string path, int options, ref FileHash hash);
        }
    }
}
