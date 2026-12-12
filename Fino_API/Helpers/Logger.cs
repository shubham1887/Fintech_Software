using FintechApp.Data;
using FintechApp.Entities;

namespace FintechApp.Helpers
{
    public class Logger
    {
        /// <summary>
        /// Passwords, tokens, auth keys, Aadhaar, PAN and card numbers are masked before a line is
        /// written. A log file is read by more people, and kept for longer, than the data it quotes.
        /// Set from Security:Masking:AppLogs at startup.
        /// </summary>
        public static bool MaskSensitiveData { get; set; } = true;

        private static string Clean(string? text) =>
            MaskSensitiveData ? FintechApp.Security.SensitiveDataMasker.Mask(text, FintechApp.Security.SensitiveDataMasker.Level.Secrets, digitShapes: true) : (text ?? string.Empty);

        public void Write(Exception ex)
        {
            try
            {
                // Log to file
                string logPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Logs");
                if (!Directory.Exists(logPath))
                    Directory.CreateDirectory(logPath);

                string fileName = $"Error_{DateTime.Now:yyyyMMdd}.log";
                string filePath = Path.Combine(logPath, fileName);

                string logMessage = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {Clean(ex.Message)}\n{ex.StackTrace}\n";
                if (ex.InnerException != null)
                {
                    logMessage += $"Inner Exception: {Clean(ex.InnerException.Message)}\n{ex.InnerException.StackTrace}\n";
                }
                logMessage += new string('-', 100) + "\n";

                File.AppendAllText(filePath, logMessage);
            }
            catch
            {
                // The app-pool identity cannot always write next to the binaries (a published
                // site under inetpub often cannot), and an error that leaves NO trace anywhere is
                // how a 500 becomes "it just says something went wrong". Fall back to the
                // process's temp directory, which it can always write, before giving up.
                TryFallback(ex);
            }
        }

        private static void TryFallback(Exception ex)
        {
            try
            {
                string dir = Path.Combine(Path.GetTempPath(), "FinoApiLogs");
                Directory.CreateDirectory(dir);
                File.AppendAllText(
                    Path.Combine(dir, $"Error_{DateTime.Now:yyyyMMdd}.log"),
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {Clean(ex.Message)}\n{ex.StackTrace}\n"
                    + (ex.InnerException != null ? $"Inner Exception: {Clean(ex.InnerException.Message)}\n{ex.InnerException.StackTrace}\n" : string.Empty)
                    + new string('-', 100) + "\n");
            }
            catch
            {
                // Fail silently - logging should not break the application
            }
        }

        public void Write(string message)
        {
            try
            {
                string logPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Logs");
                if (!Directory.Exists(logPath))
                    Directory.CreateDirectory(logPath);

                string fileName = $"Info_{DateTime.Now:yyyyMMdd}.log";
                string filePath = Path.Combine(logPath, fileName);

                string logMessage = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {Clean(message)}\n";
                File.AppendAllText(filePath, logMessage);
            }
            catch
            {
                // Fail silently
            }
        }

        public async Task WriteToDatabase(ApplicationDbContext context, int userId, string action, string module, string oldValue = "", string newValue = "")
        {
            try
            {
                var log = new AuditLog
                {
                    UserID = userId,
                    Action = action,
                    Module = module,
                    OldValue = oldValue,
                    NewValue = newValue,
                    IPAddress = string.Empty,
                    DateTime = DateTime.Now,
                    UpdatedateTime = DateTime.Now,
                    IsDeleted = false
                };

                await context.AuditLogs.AddAsync(log);
                await context.SaveChangesAsync();
            }
            catch
            {
                // Fail silently
            }
        }
    }
}
