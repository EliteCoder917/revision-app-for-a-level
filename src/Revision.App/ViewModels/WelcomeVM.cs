using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Revision.Data;
using Revision.Services;
namespace Revision.App.ViewModels;

public enum Step { Start, Offline, Create, LogIn, Verify, Forgot, Code, Reset, Import }
public sealed partial class WelcomeVM : PageVM
{
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Heading))] public partial Step Step { get; set; } = Step.Start;
    [ObservableProperty] public partial string Email { get; set; } = "";
    [ObservableProperty] public partial string Code { get; set; } = "";
    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial bool Remember { get; set; } = true;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(ResendCommand))] public partial int Cooldown { get; set; }
    [ObservableProperty] public partial bool Busy { get; set; }
    [ObservableProperty] public partial bool IsError { get; set; }
    [ObservableProperty] public partial string ImportText { get; set; } = "";
    public string Password { get; set; } = ""; public string Confirm { get; set; } = ""; public ObservableCollection<Profile> Profiles { get; } = []; Profile? _account, _guest;
    public bool CloudReady => S.Cloud.Configured; public bool HasProfiles => Profiles.Count > 0; public string Masked => CloudClient.Mask(Email);
    public string Heading => Step switch { Step.Start => Profiles.Count > 0 ? "Who's revising?" : "Revise for your A levels", Step.Offline => "Create a profile", Step.Create => "Create account", Step.LogIn => "Log in", Step.Verify => "Verify your email", Step.Forgot => "Forgot password", Step.Code => "Enter your code", Step.Reset => "Reset password", _ => "Bring your work across?" };
    public WelcomeVM(ShellVM s) : base(s) { foreach (var p in St.Profiles()) Profiles.Add(p); }

    [RelayCommand] void To(string step) { Message = step is "Create" or "LogIn" && !CloudReady ? "Accounts aren't set up for this copy of the app yet. You can work offline now and copy your work into an account later." : null; IsError = false; Code = ""; if (step is "LogIn" or "Start") S.Cloud.CancelRecovery(); Step = Enum.Parse<Step>(step); OnPropertyChanged(nameof(Masked)); }
    [RelayCommand] void Pick(Profile p) { if (p.CloudUser != null && S.Cloud.Current?.UserId != p.CloudUser) { Email = p.Email ?? ""; To("LogIn"); Message = "Log in to open this profile."; return; } Shell.SignIn(p); }
    [RelayCommand] void CreateOffline() { if (Name.Trim() == "") { Fail("Enter a name."); return; } Shell.SignIn(St.CreateProfile(Name)); }
    void Fail(string m) { IsError = true; Message = m; } void Tell(string m) { IsError = false; Message = m; }
    async Task Do(Func<Task> a) { if (Busy) return; Busy = true; Message = null; try { await a(); } catch (AuthException e) { if (e.Error == AuthError.NotVerified) { To("Verify"); Tell(e.Message); } else Fail(e.Message); } finally { Busy = false; } }
    string? CheckNew() => CloudClient.CheckPassword(Password) ?? (Password != Confirm ? "The passwords don't match." : null);

    [RelayCommand] Task Register() => Do(async () => { if ((CloudClient.CheckEmail(Email) ?? CheckNew()) is { } e) { Fail(e); return; } if (await S.Cloud.SignUp(Email, Password, Remember) is { } made) { Done(made); return; } To("Verify"); _ = Cool(); });
    [RelayCommand] Task LogIn() => Do(async () => { if (CloudClient.CheckEmail(Email) is { } e) { Fail(e); return; } if (Password == "") { Fail("Enter your password."); return; } Done(await S.Cloud.LogIn(Email, Password, Remember)); });
    [RelayCommand] Task Verify() => Do(async () => { if (Code.Trim().Length < 6) { Fail("Enter the 6-digit code from your email."); return; } Done(await S.Cloud.VerifyEmail(Email, Code, Remember)); });
    [RelayCommand(CanExecute = nameof(CanResend))] Task Resend() => Do(async () => { if (Step == Step.Code) await S.Cloud.ForgotPassword(Email); else await S.Cloud.Resend(Email); Tell("We've sent a new code. Older codes no longer work."); _ = Cool(); }); bool CanResend() => Cooldown == 0;
    async Task Cool() { for (Cooldown = 60; Cooldown > 0; Cooldown--) await Task.Delay(1000); }
    [RelayCommand] Task Forgot() => Do(async () => { if (CloudClient.CheckEmail(Email) is { } e) { Fail(e); return; } await S.Cloud.ForgotPassword(Email); To("Code"); Tell("If that address has an account, a code is on its way."); _ = Cool(); });
    [RelayCommand] Task CheckCode() => Do(async () => { await S.Cloud.VerifyRecovery(Email, Code); Password = Confirm = ""; To("Reset"); });
    [RelayCommand] Task Reset() => Do(async () => { if (!S.Cloud.CanReset) { To("Forgot"); return; } if (CheckNew() is { } e) { Fail(e); return; } await S.Cloud.ResetPassword(Password); Password = Confirm = ""; To("LogIn"); Tell("Your password has changed. Log in with the new one."); });

    void Done(AuthSession a)
    {
        Password = Confirm = ""; var p = St.ProfileForCloud(a.UserId); if (p == null) { p = St.CreateProfile(a.Email.Split('@')[0]); St.LinkCloud(p.Id, a.UserId, a.Email); p = St.ProfileForCloud(a.UserId)!; } _account = p;
        _guest = St.Profiles().FirstOrDefault(g => g.CloudUser == null && St.HasWork(g.Id) && St.Setting(p.Id, "imported:" + g.Id) == null && St.Setting(p.Id, "kept:" + g.Id) == null); if (_guest == null) { Shell.SignIn(p); return; }
        ImportText = $"The offline profile “{_guest.Name}” has {St.Courses(_guest.Id, true).Count} subjects, {St.Sessions(_guest.Id).Count} sessions and {St.SubmissionsByProfile(_guest.Id).Count} answered questions. You can copy them into your account once. The offline profile stays as it is."; To("Import");
    }
    [RelayCommand] void ImportGuest() { St.ImportGuest(_guest!.Id, _account!.Id); Shell.SignIn(_account); }
    [RelayCommand] void KeepSeparate() { St.SetSetting(_account!.Id, "kept:" + _guest!.Id, "1"); Shell.SignIn(_account); }
}
