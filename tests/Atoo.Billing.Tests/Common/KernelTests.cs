using System.Security.Cryptography;
using System.Text;

namespace Atoo.Billing.Tests.Common;

/// <summary>
/// Le dossier <c>Kernel</c> est recopié d'atoo-contracts, à l'identique dans
/// les trois services C#. Une correction faite dans un seul service laisserait
/// les deux autres avec le défaut : ce test échoue si un fichier est touché ici.
/// Pour le modifier : atoo-contracts, <c>csharp/README.md</c>.
/// </summary>
public sealed class KernelTests
{
    [Fact]
    public void Le_code_commun_est_celui_d_atoo_contracts()
    {
        var folder = Path.Combine(Root(), "src", "Atoo.Billing.Api", "Kernel");
        var expected = File.ReadAllLines(Path.Combine(folder, "empreintes.sha256")).Where(line => line.Length > 0).ToArray();
        var actual = Directory.GetFiles(folder, "*.cs")
            .OrderBy(Path.GetFileName, StringComparer.Ordinal)
            .Select(file => $"{Fingerprint(file)}  {Path.GetFileName(file)}")
            .ToArray();

        Assert.NotEmpty(expected);
        Assert.Equal(expected, actual);
    }

    /// <summary>Git peut changer les fins de ligne sous Windows : elles ne comptent pas.</summary>
    private static string Fingerprint(string file)
    {
        var text = File.ReadAllText(file).Replace("\r\n", "\n", StringComparison.Ordinal);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    private static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Atoo.Billing.slnx")))
        {
            directory = directory.Parent;
        }
        return directory?.FullName ?? throw new InvalidOperationException("Racine du dépôt introuvable.");
    }
}
