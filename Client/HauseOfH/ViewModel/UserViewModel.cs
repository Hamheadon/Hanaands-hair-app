using System;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using HauseOfH.Model;
using HauseOfH.Service;
namespace HauseOfH.ViewModel;

public partial class UserViewModel : BaseVM
{
    public User user {get; private set;}

    [ObservableProperty]
    public string name;

    [ObservableProperty]
    public bool profileImageFetched = false;

    [ObservableProperty]
    public string profileImage;

    public UserViewModel(User user, CloudService cloudService) : base(cloudService)
    {
        this.user = user;
        Name = user.Username;
        FetchProfileImage();
    }

    public async void FetchProfileImage()
    {
        if (user == null)
        {
            return;
        }

        try
        {
            ProfileImage = await cloudService.FetchUserProfileImage(user.Uid);
            if (string.IsNullOrEmpty(ProfileImage))
            {   
                ProfileImageFetched = false;
            }
            else
            {
                ProfileImageFetched = true;
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Error fetching profile image: {ex.Message}");
            ProfileImageFetched = false;
        }
    }

}
