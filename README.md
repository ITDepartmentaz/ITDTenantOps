# ITD TenantOps

ITD TenantOps is a Windows desktop app for the administrator of a group of companies that has several Microsoft 365 tenants. You sign in once and then see and manage users, groups and SharePoint folder access across all tenants from one window.

![The Users page](docs/images/users.png)

## Why this app exists

When each company in a group has its own Microsoft 365 tenant, everyday administration means switching between tenants, admin centers and accounts. This app was built for that situation. It replaces a set of PowerShell scripts that did the same jobs one tenant at a time.

The model is simple:

- **One operator account.** The administrator works from one account in the home tenant. In every partner tenant this account is a guest with the Global Administrator role.
- **One window.** Users and groups from all tenants appear in the same lists, with a coloured tenant marker on each row.
- **Folder access through groups.** Access to folders in a SharePoint document library is granted only through Microsoft Entra security groups, never to people directly. You can always see who has access and why.

It's meant for groups of companies that:

- run several Microsoft 365 tenants (Microsoft Entra ID Free is enough);
- don't have a Cloud Solution Provider (CSP) or partner relationship between those tenants;
- don't want to run a server: the app is a single executable that runs on the administrator's PC.

## Features

### Users

- Load users from all tenants at once, or from one tenant.
- Filter by tenant, type (member or guest), sign-in status, license, domain and department, or search by name and username.
- Export the list to CSV, as one file or one file per domain.
- Act on the selected user:
  - block or unblock sign-in;
  - revoke sessions;
  - reset password;
  - reset MFA;
  - manage licenses;
  - add to groups;
  - offboard.
- Add a new user.

### Groups

- See the groups of every tenant, with their type, members and owners.
- Add and remove members and owners, and create or delete groups.
- Groups that Microsoft Graph can't change are labelled and protected from edits. These are synced, dynamic, mail-enabled security, distribution and role-assignable groups.

### Folder access

- Browse the folders of the configured SharePoint document library. Each folder shows whether it's **closed** (managed by this app), **custom**, **open** or **inherited**.
- See who has access to a folder, and at which level.
- Close a folder, then grant, change or remove access, for one folder or several at once.
- Invite guests.
- Look up everything one person can access.

See [How folder access works](#how-folder-access-works) for the model behind this page.

### Report

A read-only overview of each tenant:

- licenses (paid and free, assigned and available);
- administrators and their roles;
- MFA status;
- security defaults;
- Microsoft 365 activity.

The report is saved as HTML and CSV in the output folder.

### Tenant admins

![Tenant admins page](docs/images/tenant-admins.png)

- Check whether the operator account holds Global Administrator in each tenant.
- **Set up access** for a partner tenant in one step:
  1. The partner tenant's own administrator signs in once.
  2. The app invites the operator as a guest. No invitation email is sent.
  3. The app assigns the Global Administrator role to the operator.

  The operator then accepts the invitation once with **Open invitation**.

### Action log

![Action log page](docs/images/action-log.png)

Every change made in the app is recorded, including failed attempts, with:

- the time and the operator;
- the tenant and the action;
- the target and the result.

You can search the log, show errors only, and export it to CSV. Passwords are never logged.

### Settings

![Settings page](docs/images/settings.png)

Everything that the setup wizard configures can be changed later in Settings:

- the app registration and sign-in;
- the tenant list;
- organization details;
- SharePoint;
- partner companies;
- people who always get read access.

### Safeguards

- **Confirmation.** Every change asks for confirmation in a dialog that names the action and the target.
- **Selected row.** Actions apply to the highlighted row, which is captured when you click.
- **Your own account.** Actions on the signed-in operator's own account are blocked.
- **Logging.** Every change is written to the action log.

## How it works

- **App registration.** The app uses one app registration in your home tenant. It's a multitenant public client with the redirect URI `http://localhost`. It has only delegated permissions and no client secret or certificate. The app can only do what the signed-in administrator is allowed to do.
- **Sign-in.** You sign in once in the system browser, using the Microsoft Authentication Library (MSAL). After that the app gets a separate token for each tenant without asking again.
- **Admin consent.** Each tenant grants admin consent to the app registration once.
- **Partner tenants.** The operator account is a guest with the Global Administrator role in each partner tenant, so the same sign-in works everywhere.
- **APIs.** Users, groups, roles, licenses and reports use Microsoft Graph. Folder permissions use the SharePoint REST API, because Microsoft Graph can't break permission inheritance on a folder or assign SharePoint permission levels.
- **Local storage.** Settings, the token cache and the action log are stored on your PC in `%LOCALAPPDATA%\ITD TenantOps`. The token cache is encrypted with Windows DPAPI for your Windows account.
- **No server, no telemetry.** The app talks only to Microsoft sign-in, Microsoft Graph and your SharePoint sites.

## How folder access works

Folder access applies to one document library on one SharePoint site in the home tenant.

### Closed folders and their groups

Closing a folder does three things:

1. It breaks permission inheritance on the folder without copying the parent's permissions. Subfolders aren't changed.
2. It creates four Microsoft Entra security groups:
   - `<prefix>-<key>-RestrictedView`
   - `<prefix>-<key>-Read`
   - `<prefix>-<key>-NoDelete`
   - `<prefix>-<key>-Contribute`
3. It gives each group its permission level on the folder. The site owners keep full control.

`<prefix>` is the folder group prefix from Settings. `<key>` is the folder name; when two folders share a name, the parent folder's name is added.

Optionally, the people who had access to the parent folder are copied in with the same levels.

After that, granting access means adding a person to one of the four groups.

### Access levels

| Access level in the app | Default SharePoint permission level | What people can do |
| --- | --- | --- |
| Restricted view | Restricted View | View files in the browser, without downloading. |
| Read | Read | View and download. |
| Edit without delete | Contribute without Delete (custom) | View, add and change files, but not delete them. |
| Edit | Contribute | View, add, change and delete. |

**Contribute without Delete** isn't built into SharePoint. The setup wizard or Settings creates it for you: it's Contribute without the delete permissions. You can map each access level to any permission level on the site.

### Internal people, guests and partner companies

- **Internal people.** Anyone whose email domain is in the internal domains list (set in Settings → Organization) counts as internal. Internal people must already be members or visitors of the site. The app checks this and warns you.
- **Guests.** Anyone else is a guest. When you grant access to an email address that isn't in the tenant yet, the app can invite that person as a guest.
- **Partner companies.** Guests need a way into the site itself, which partner companies provide.
  1. Each partner company has an **entry group** that is a member of the site's Visitors group.
  2. The company's email domains link it to that group.
  3. A guest whose domain matches a partner company is added to that company's entry group, which gives them entry to the site. They only see the folders they've been granted.

### Always read

You can list people who should be able to read every managed folder, for example management or auditors. When you close a folder, these people are added to its Read group automatically.

## Requirements

- Windows 10 or Windows 11, x64.
- Nothing else to install: `ITD.TenantOps.exe` is a self-contained single file that includes the .NET runtime.
- **To set up the app:** a Global Administrator in the home tenant, to create the app registration and grant admin consent.
- **For daily work:** an operator account that is a Global Administrator in the home tenant and a guest Global Administrator in each partner tenant. The **Tenant admins** page can set this up.
- **For Folder access:** the operator must be an owner of the SharePoint site.

## Getting started

Run `ITD.TenantOps.exe`. On the first start a setup wizard opens. Optional steps can be skipped and finished later in Settings.

![Setup wizard](docs/images/setup-wizard.png)

### Step 1: App registration

Choose how the app signs in. The recommended option is **App registration created by this app**.

| Option | When to use it |
| --- | --- |
| **App registration created by this app** (recommended) | Select **Create app registration** and sign in as a Global Administrator of the home tenant. The app creates a multitenant app registration named *ITD TenantOps* with the permissions below and grants admin consent in the home tenant. Every page works. |
| **Existing app registration** | Enter the application (client) ID of a registration you already have. It must be a multitenant public client with the redirect URI `http://localhost` and the [permissions below](#permissions). |
| **Microsoft Graph Command Line Tools** | Nothing to register, which is useful for a quick look. This Microsoft app can't get SharePoint tokens, so **Folder access doesn't work** with it. |

To create the registration, the app signs in once through Microsoft Graph Command Line Tools with `Application.ReadWrite.All` and `DelegatedPermissionGrant.ReadWrite.All`. That temporary sign-in is removed from the token cache right away.

When the registration is ready, select **Sign in** and sign in with the operator account. The app detects the home tenant automatically.

### Step 2: Tenants

1. Select **Add tenant** and enter a tenant's domain. The tenant ID is looked up automatically.
2. Give the tenant a display name.
3. Repeat for each tenant. Use **Move up** and **Move down** to set the order in which tenants appear.
4. For each partner tenant, select the tenant and then **Admin consent**. A Global Administrator of that tenant accepts the permissions in the browser.
5. Select **Test connection** to check that the app can read the tenant.

> [!TIP]
> If a tenant shows **Insufficient privileges** right after admin consent, the token was issued before the consent took effect. The app retries once with a fresh token automatically. If the message stays, wait a minute and select **Refresh** (or **Test connection** in Settings).

### Step 3: Organization (optional)

- **Internal domains:** the email domains of your own companies. People with other domains count as guests.
- **Usage location:** the two-letter country code used when you assign licenses.
- **Output folder:** where reports and exports are saved. The default is `Documents\ITD TenantOps`.

### Step 4: SharePoint (optional)

Skip this step if you don't need Folder access.

1. Enter the site URL, for example `https://contoso.sharepoint.com/sites/Finance`, and select **Connect**.
2. Check the **document library**. The site's default library (*Documents*) is selected automatically.
3. Set the **folder group prefix** and **company group prefix**. If folders were already closed with groups, use the same prefix so those folders are recognised. For a new setup the app suggests `SP-<site name>`.
4. Map each access level to a **permission level** on the site.
5. If the site doesn't have *Contribute without Delete* yet, select **Create "Edit without delete" level**.

### Step 5: Partner companies (optional)

- Add each partner company with its email domains, then create its entry group.
- Add the people who should **always read** every managed folder.

Select **Finish**. You can change all of this later in **Settings**.

## Permissions

All permissions are **delegated**: the app acts as the signed-in administrator and can never do more than that person can.

| API | Permission | Why the app needs it |
| --- | --- | --- |
| Microsoft Graph | `User.ReadWrite.All` | List users, create users, block sign-in, change properties and licenses. |
| Microsoft Graph | `Group.ReadWrite.All` | List, create and delete groups. |
| Microsoft Graph | `GroupMember.ReadWrite.All` | Add and remove group members and owners. |
| Microsoft Graph | `Directory.Read.All` | Read directory objects, subscriptions and the operator's own roles. |
| Microsoft Graph | `Directory.AccessAsUser.All` | Directory changes that need the administrator's full rights, such as resetting passwords and revoking sessions. |
| Microsoft Graph | `UserAuthenticationMethod.ReadWrite.All` | Show MFA methods and reset MFA. |
| Microsoft Graph | `RoleManagement.ReadWrite.Directory` | List administrators and assign the Global Administrator role in Tenant admins. |
| Microsoft Graph | `User.Invite.All` | Invite guests, including the operator in partner tenants. |
| Microsoft Graph | `Reports.Read.All` | Microsoft 365 activity data for the Report page. |
| Microsoft Graph | `Policy.Read.All` | Security defaults status for the report. |
| Microsoft Graph | `Organization.Read.All` | Tenant name and license information. |
| SharePoint | `AllSites.FullControl` | Break inheritance on folders, assign permission levels and create the *Contribute without Delete* level. |

## Security and privacy

### What is stored on your PC

Everything is stored for the current Windows user in `%LOCALAPPDATA%\ITD TenantOps\`:

| Path | Contents |
| --- | --- |
| `config.json` | Settings: tenant IDs and names, domains, the site URL, group prefixes, partner companies. No passwords or secrets. |
| `cache\msal.cache` | The token cache, encrypted with Windows DPAPI so only your Windows account can read it. |
| `logs\actions-YYYY-MM.jsonl` | The action log, one file per month. |
| `logs\errors.log` | Technical details of unexpected errors. |

Reports and exports go to the output folder you chose.

To keep settings, cache and logs in another folder (for example for testing), start the app with `--data <folder>`.

### What leaves your PC

The app sends requests only to Microsoft endpoints:

- Microsoft sign-in (`login.microsoftonline.com`);
- Microsoft Graph (`graph.microsoft.com`);
- your SharePoint sites (`*.sharepoint.com`).

There is no telemetry, no update check and no server of our own.

### Signing out and removing the app

1. **Sign out.** Use **Sign out** in the account menu (top right) or in Settings. This removes all accounts and deletes the token cache file.
2. **Delete local data.** Delete the `%LOCALAPPDATA%\ITD TenantOps` folder to remove settings, the token cache and the logs.
3. **Remove the app registration.** In the [Microsoft Entra admin center](https://entra.microsoft.com), go to **Identity** > **Applications** > **App registrations** and delete *ITD TenantOps*.
4. **Remove partner consent.** In each partner tenant, go to **Enterprise applications** in the Microsoft Entra admin center and delete *ITD TenantOps* to remove its consent.

## Build from source

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) on Windows.

To run the tests and publish the single-file executable to `publish\ITD.TenantOps.exe`:

```powershell
./build.ps1
```

To run each step yourself:

```powershell
dotnet build ITD.TenantOps.sln
dotnet test tests/ITD.TenantOps.Tests
dotnet publish src/ITD.TenantOps -c Release -r win-x64 -o publish
```

Project layout:

```
src/ITD.TenantOps.Core   sign-in (MSAL), Microsoft Graph and SharePoint REST clients, services, report, UI text
src/ITD.TenantOps        WPF app (MVVM, CommunityToolkit.Mvvm, Fluent theme)
tests/                     unit tests (xUnit)
docs/images                screenshots for this guide (sample tenants only)
```

All UI text is in `src/ITD.TenantOps.Core/Localization/Strings.resx`. A test checks that every key used in code and XAML exists there.

## License

[MIT](LICENSE)
