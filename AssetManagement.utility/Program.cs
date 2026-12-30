using System;
using System.IO;

class Program
{
    static void Main()
    {
        string logPath = @"C:\Users\ChhaganSinha\source\repos\Asset Management2\AssetManagement\Server\logs\AssetManagement.Server20260713.log";
        string copyPath = "./log_copy.txt";

        try
        {
            using (var srcStream = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var destStream = new FileStream(copyPath, FileMode.Create, FileAccess.Write))
            {
                srcStream.CopyTo(destStream);
            }

            var lines = File.ReadAllLines(copyPath);
            Console.WriteLine("Searching for all /odata/CertificateGenerationRecord hits:");

            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                if (line.Contains("/odata/CertificateGenerationRecord"))
                {
                    Console.WriteLine($"\n[Line {i+1}]: {line}");
                    // Print surrounding 3 lines
                    int start = Math.Max(0, i - 2);
                    int end = Math.Min(lines.Length - 1, i + 5);
                    for (int j = start; j <= end; j++)
                    {
                        if (j != i)
                        {
                            Console.WriteLine($"  [{j+1}]: {lines[j]}");
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error: {ex.Message}");
        }
    }
}
