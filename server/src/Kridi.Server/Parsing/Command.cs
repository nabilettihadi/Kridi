namespace Kridi.Server.Parsing;

public enum CommandKind
{
    /// <summary>Le client a pris à crédit (zid / kteb / khda).</summary>
    Credit,

    /// <summary>Le client a payé (khlles / dfe3).</summary>
    Payment,

    /// <summary>Combien doit un client (ch7al 3la).</summary>
    Balance,

    /// <summary>Liste des clients qui doivent (chkoun li 3lih).</summary>
    List,

    /// <summary>Envoyer un rappel au client (fakker).</summary>
    Remind,

    /// <summary>Annuler la dernière opération (lghi).</summary>
    Undo,

    Help,
    Unknown,
}

/// <summary>Commande comprise à partir d'un message (texte ou vocal transcrit).</summary>
/// <param name="Amount">Montant en dirhams, déjà converti si le message était en ryals.</param>
public record ParsedCommand(CommandKind Kind, string? Customer = null, decimal? Amount = null, string? Note = null)
{
    public static readonly ParsedCommand Unknown = new(CommandKind.Unknown);

    /// <summary>La commande contient tout ce qu'il faut pour être exécutée.</summary>
    public bool IsComplete => Kind switch
    {
        CommandKind.Credit or CommandKind.Payment => !string.IsNullOrWhiteSpace(Customer) && Amount is > 0,
        CommandKind.Balance or CommandKind.Remind => !string.IsNullOrWhiteSpace(Customer),
        CommandKind.Unknown => false,
        _ => true,
    };
}

public interface ICommandParser
{
    /// <param name="knownCustomers">Noms des clients du commerce, pour aider l'interprétation.</param>
    Task<ParsedCommand> ParseAsync(string text, IReadOnlyList<string> knownCustomers, CancellationToken ct = default);
}
