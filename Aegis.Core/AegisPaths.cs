namespace Aegis.Core;

public static class AegisPaths
{
    public static string DataDir
    {
        get
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Aegis");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }
}
