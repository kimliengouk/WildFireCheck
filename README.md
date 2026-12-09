# WildFireCheck

Source code for wildfirecheck.com and its apps.

| Folder | What it is |
|---|---|
| `Web/` | Website: ASP.NET WebForms, .NET Framework 4.8, MySQL |
| `iOS/` | iPhone app: SwiftUI, iOS 17 |
| `Android/` | Android app: Kotlin / Jetpack Compose |

## Secrets are not in this repository

In `Web/WildFireCheck/WildFireCheck/Web.config` the following were blanked or replaced with `YOUR_...` placeholders:

- the database connection string (server, user, password, database)
- `AdminPasswordHash`
- `Smtp:User`, `Smtp:Password`
- `machineKey` `validationKey` / `decryptionKey`

Keep the real `Web.config` on the server and on your own PC. Do not commit it here.
The `App_Data` folder (logs) is also excluded.

After cloning, open the solution in Visual Studio and run **Restore NuGet Packages** before building.
