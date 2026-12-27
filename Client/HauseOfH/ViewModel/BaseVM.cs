using System.Diagnostics;
using System.Windows.Input;
using HauseOfH.Service;
using CommunityToolkit.Mvvm.ComponentModel;

namespace HauseOfH.ViewModel;

public partial class BaseVM : ObservableObject

{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotBusy))]
    public bool isBusy = false;

    public bool IsNotBusy => !IsBusy;

    public bool trueValue { get; } = true;
    public bool falseValue { get; } = false;

    [ObservableProperty]
    public string busyMessage;

    [ObservableProperty]
    public bool isRefreshing;

    [ObservableProperty]
    public bool isAdmin = false;
    public ICommand Refresh { get; }

    protected CloudService cloudService;



    public BaseVM(CloudService cloudService)
    {
        Debug.WriteLine("Injecting CloudService into BaseViewModel");
        this.cloudService = cloudService;
        IsAdmin = cloudService.loggedIn && cloudService.isAdmin;
        Refresh = new Command(async () => await refreshAll());

    }

    public BaseVM()
    {
        Refresh = new Command(async () => await refreshAll());
    }

    public virtual async Task refreshAll() { }


    protected void DoSetUps()
    {
        App.Current.RequestedThemeChanged += OnRequestedThemeChanged;
        if (App.Current.RequestedTheme == AppTheme.Dark)
        {
            ApplyTheme(true);
        }
        else if (App.Current.RequestedTheme == AppTheme.Light)
        {
            ApplyTheme(false);
        }
        IsBusy = false;
    }

    private void OnRequestedThemeChanged(object sender, AppThemeChangedEventArgs e)
    {
        // Get the new theme
        var newTheme = e.RequestedTheme;

        // Handle the theme change here
        if (newTheme == AppTheme.Dark)
        {
            ApplyTheme(true);
        }
        else if (newTheme == AppTheme.Light)
        {
            ApplyTheme(false);
        }
    }

    public virtual void ApplyTheme(bool isDark) { }



}



