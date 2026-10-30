namespace campusfix.Models;

public class ManageAccountsViewModel
{
    public List<ManagedAccountViewModel> Students { get; set; } = new();
    public List<ManagedAccountViewModel> Staff { get; set; } = new();
}
