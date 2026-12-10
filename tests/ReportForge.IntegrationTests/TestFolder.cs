namespace AspNet.Core.ReportForge.IntegrationTests;

internal static class TestFolder
{
    /// <summary>
    /// Deletes a scratch folder. Windows can keep a just-closed file locked for a moment (a PDF being finished, a
    /// scanner), so a locked file is retried and then left behind: it is only temporary space.
    /// </summary>
    public static void Delete(DirectoryInfo folder)
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            try
            {
                folder.Delete(recursive: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt == 19) return;
                Thread.Sleep(100);
            }
        }
    }
}
