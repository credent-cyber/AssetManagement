using System;
using System.Collections.Generic;
using System.Linq;

namespace AssetManagement.Client.Services
{
    public class CompanySelectionService
    {
        public event Action? OnChange;
        public event Action<List<string>>? OnCompaniesChanged;
        public event Action<string>? OnCompanyChanged;

        private List<string> _companies = new();
        private List<string> _selectedCompanies = new();

        public List<string> Companies => _companies;
        public List<string> SelectedCompanies => _selectedCompanies;

        public string SelectedCompany => _selectedCompanies.FirstOrDefault() ?? string.Empty;

        public void SetCompanies(List<string> companies)
        {
            _companies = companies ?? new List<string>();
            NotifyStateChanged();
        }

        public void SelectCompanies(List<string> companies)
        {
            _selectedCompanies = companies ?? new List<string>();
            OnCompaniesChanged?.Invoke(_selectedCompanies);
            OnCompanyChanged?.Invoke(SelectedCompany);
            NotifyStateChanged();
        }

        public void ToggleCompany(string company)
        {
            if (_selectedCompanies.Contains(company))
            {
                _selectedCompanies.Remove(company);
            }
            else
            {
                _selectedCompanies.Add(company);
            }
            OnCompaniesChanged?.Invoke(_selectedCompanies);
            OnCompanyChanged?.Invoke(SelectedCompany);
            NotifyStateChanged();
        }

        public void SelectCompany(string company)
        {
            SelectCompanies(new List<string> { company });
        }

        private void NotifyStateChanged() => OnChange?.Invoke();
    }
}
