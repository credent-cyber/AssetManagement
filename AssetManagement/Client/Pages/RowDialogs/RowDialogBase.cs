using Microsoft.AspNetCore.Components;

namespace AssetManagement.Client.Pages.RowDialogs
{
    /// <summary>
    /// A dialog a grid row opens: View, Share, Delete, Unallocate and the like.
    ///
    /// These were GridBlazor cell components — a button drawn in the row with its dialog behind it.
    /// NexGrid draws the row's buttons itself, so a dialog is now mounted by the page when its
    /// button is clicked, opens as it mounts, and tells the page when it has closed so the page can
    /// unmount it again. Its markup and its calls to the server are unchanged.
    /// </summary>
    public abstract class RowDialogBase<TItem> : ComponentBase
    {
        /// <summary>The row the button was clicked on.</summary>
        [Parameter, EditorRequired] public TItem Item { get; set; } = default!;

        /// <summary>The dialog has closed; the page should stop rendering it.</summary>
        [Parameter] public EventCallback OnClosed { get; set; }

        /// <summary>The dialog changed data, so the grid behind it should reload.</summary>
        [Parameter] public EventCallback OnChanged { get; set; }

        protected bool show;

        protected override async Task OnInitializedAsync()
        {
            show = true;
            await OpenAsync();
        }

        /// <summary>What the old button's click did before showing the dialog: load, send, prepare.</summary>
        protected virtual Task OpenAsync() => Task.CompletedTask;

        protected Task CloseAsync()
        {
            show = false;
            return OnClosed.InvokeAsync();
        }

        protected Task ChangedAsync() => OnChanged.InvokeAsync();
    }
}
