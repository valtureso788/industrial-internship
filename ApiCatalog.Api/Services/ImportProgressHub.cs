using Microsoft.AspNetCore.SignalR;

namespace ApiCatalog.Api.Services;

public sealed class ImportProgressHub : Hub
{
    public Task JoinImport(string jobId)
    {
        if (!Guid.TryParse(jobId, out var parsedJobId))
        {
            throw new HubException("Некорректный идентификатор импорта.");
        }

        return Groups.AddToGroupAsync(Context.ConnectionId, parsedJobId.ToString("N"));
    }
}

public sealed record ImportProgress(
    Guid JobId,
    string Status,
    int TotalRows,
    int ProcessedRows,
    int AcceptedRows,
    int RejectedRows,
    int AccessBindingsUpdated,
    string? FailureMessage);
