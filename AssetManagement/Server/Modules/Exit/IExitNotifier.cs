using System.Threading.Tasks;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.Modules.Exit;

namespace AssetManagement.Server.Modules.Exit
{
    /// <summary>
    /// Outward notifications triggered by exit & clearance workflow events:
    /// In-app notifications, email, mobile push, and SignalR live updates.
    /// </summary>
    public interface IExitNotifier
    {
        Task OnResignationSubmittedAsync(ExitCase exitCase, Employee employee, Employee? manager);
        Task OnResignationDecidedAsync(ExitCase exitCase, Employee employee, Employee decider, bool approved);
        Task OnResignationWithdrawnAsync(ExitCase exitCase, Employee employee, Employee? manager);
        Task OnClearanceTasksAssignedAsync(ExitCase exitCase, Employee employee, List<ExitClearanceItem> items);
        Task OnClearanceItemDecidedAsync(ExitClearanceItem item, ExitCase exitCase, Employee employee, Employee decider);
        Task OnExitCompletedAsync(ExitCase exitCase, Employee employee);
        Task SendOverdueClearanceRemindersAsync();
    }
}

