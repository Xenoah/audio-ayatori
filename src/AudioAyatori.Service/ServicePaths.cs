namespace AudioAyatori.Service;

public static class ServicePaths
{
    public static string DesiredCableConfiguration
    {
        get
        {
            var programData = Environment.GetFolderPath(
                Environment.SpecialFolder.CommonApplicationData);
            if (string.IsNullOrWhiteSpace(programData))
            {
                throw new InvalidOperationException("Windows did not provide a ProgramData path.");
            }

            return Path.Combine(
                programData,
                "AudioAyatori",
                "virtual-cables.json");
        }
    }
}
