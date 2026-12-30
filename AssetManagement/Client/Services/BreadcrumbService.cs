using System;
using System.Collections.Generic;
using AssetManagement.Client.Shared;

namespace AssetManagement.Client.Services
{
    public class BreadcrumbService
    {
        public event Action? OnChange;
        private List<ClientBreadcrumbItem> _items = new();

        public List<ClientBreadcrumbItem> Items => _items;

        public void SetItems(List<ClientBreadcrumbItem> items)
        {
            _items = items ?? new List<ClientBreadcrumbItem>();
            NotifyStateChanged();
        }

        private void NotifyStateChanged() => OnChange?.Invoke();
    }
}
