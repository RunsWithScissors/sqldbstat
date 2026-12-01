using System;
using Microsoft.Data.SqlClient;
using Microsoft.VisualStudio.Shell;

// SSMS integration assemblies. These are NOT on NuGet -- referenced by HintPath from the
// SSMS install folder (see the .csproj). The object model has drifted across SSMS
// releases, so everything here is wrapped defensively: if it can't read a connection,
// it returns null and the caller shows a "select a node" message rather than crashing.
using Microsoft.SqlServer.Management.Common;
using Microsoft.SqlServer.Management.UI.VSIntegration.ObjectExplorer;

namespace SqlDbStat.Services
{
    /// <summary>
    /// Discovers the current SQL connection from the node selected in Object Explorer,
    /// so the extension can reuse the server/credentials SSMS already authenticated with.
    /// </summary>
    public static class SsmsConnectionHelper
    {
        public sealed class ConnectionTarget
        {
            public string ConnectionString { get; set; }
            public string ServerName { get; set; }
            /// <summary>Database the user was focused on, or null to sweep the whole instance.</summary>
            public string Database { get; set; }
        }

        public static ConnectionTarget TryGetCurrent()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                // The Object Explorer service is a global VS service in SSMS.
                var oe = Package.GetGlobalService(typeof(IObjectExplorerService)) as IObjectExplorerService;
                if (oe == null) return null;

                oe.GetSelectedNodes(out int count, out INodeInformation[] nodes);
                if (count == 0 || nodes == null || nodes.Length == 0) return null;

                var node = nodes[0];

                // INodeInformation.Connection is a SqlOlapConnectionInfoBase (usually a
                // SqlConnectionInfo). Base exposes ServerName/UserName/Password; the derived
                // SqlConnectionInfo adds UseIntegratedSecurity.
                var conn = node.Connection;
                if (conn == null || string.IsNullOrEmpty(conn.ServerName)) return null;

                var csb = new SqlConnectionStringBuilder
                {
                    DataSource = conn.ServerName,
                    TrustServerCertificate = true   // legacy instances (SQL 2012) often lack a cert
                };

                bool integrated = (conn as SqlConnectionInfo)?.UseIntegratedSecurity
                                  ?? string.IsNullOrEmpty(conn.UserName);
                if (integrated)
                {
                    csb.IntegratedSecurity = true;
                }
                else
                {
                    csb.UserID = conn.UserName;
                    csb.Password = conn.Password;
                }

                // The node's URN tells us whether a specific database was selected.
                var db = TryGetDatabaseFromUrn(node.UrnPath);
                if (!string.IsNullOrEmpty(db)) csb.InitialCatalog = db;

                return new ConnectionTarget
                {
                    ConnectionString = csb.ConnectionString,
                    ServerName = csb.DataSource,
                    Database = db
                };
            }
            catch
            {
                // Object model mismatch on this SSMS build -> caller handles null.
                return null;
            }
        }

        // URN looks like: Server[@Name='X']/Database[@Name='Sales']/Table[...]
        private static string TryGetDatabaseFromUrn(string urn)
        {
            if (string.IsNullOrEmpty(urn)) return null;
            const string marker = "Database[@Name='";
            int i = urn.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (i < 0) return null;
            i += marker.Length;
            int j = urn.IndexOf('\'', i);
            return j > i ? urn.Substring(i, j - i) : null;
        }
    }
}
