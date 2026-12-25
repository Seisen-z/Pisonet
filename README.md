# 4-PC Pisonet Timer & Mobile Approval System

Complete workspace for the voucher-free 4-PC pisonet management system built with **C# (.NET 8 WinForms)**, **Supabase**, **VBScript + Task Scheduler**, and **React (Vite)**.

## Workspace Structure

```text
Pisonet/
├── supabase/
│   └── schema.sql            # Phase 1: Tables, access rules and server functions
├── PisonetClient/
│   ├── PisonetClient.csproj  # Phase 2: .NET 8 WinForms project
│   └── Program.cs            # Fullscreen lockscreen, timer overlay, offline Owner PIN
├── Watchdog/
│   └── Watchdog.vbs          # Phase 3: Anti-end-task watchdog for Task Scheduler
└── pisonet-dashboard/        # Phase 4: React + Vite mobile/web owner dashboard
    ├── .env.example
    ├── .env.local
    └── src/App.jsx
```

## Quick Setup

1. **Supabase**: Run `supabase/schema.sql` in the SQL Editor (new project or upgrade). Then open **Table Editor > shop_settings** and type the owner password in `owner_key`. Edit that cell any time to change it; every device is signed out.
2. **Owner Dashboard**: Put the Supabase URL and `anon` key in `pisonet-dashboard/.env.local` for local use and `.env.production` for Vercel (Root Directory `pisonet-dashboard`, no environment variables needed), then `npm install` and `npm run dev`.
3. **PC Client**: Set `SUPABASE_URL` and `SUPABASE_ANON_KEY` in `PisonetClient/Program.cs`, then build:
   ```powershell
   cd PisonetClient
   dotnet publish -c Release
   ```
   Only `PisonetClient.exe` from the publish folder is needed. Rename it to `PisonetSetup.exe` and upload it to a GitHub release. .NET is built in.
4. **Install on each PC**: In the dashboard press **Add PC**. On the PC, open `PisonetSetup.exe`, allow administrator access and enter a PC name, a PIN (8+ characters) and the pairing code. It copies itself to `C:\Program Files\Pisonet`, starts at every Windows login and locks the PC. It also disables Task Manager, Settings and Control Panel and hides Lock, Sign out, Switch user and Change a password on every account.
5. **Owner menu**: On the lock screen press **Owner PIN** and enter the PIN. You can turn Pisonet off for maintenance, turn it on, pair again or uninstall. **Close** leaves it off until the PC is restarted or shut down (setup turns off Windows Fast Startup so both count). When it is off, open `C:\Program Files\Pisonet\PisonetClient.exe` to get the menu again. To update, exit with the PIN, open the new `PisonetSetup.exe` and choose **Update and lock this PC**. If you forget the PIN, run the EXE with `--setup` as administrator and pair again.
   When time runs out the PC locks and shows the time selection again. It never shuts down by itself. A full-screen game is minimized and comes back when time is added. A thin line at the top of the screen shows the time left: orange at 5 minutes, red for the whole last minute. **Extend time** in the dashboard adds paid time to a PC that is in use or whose time just ran out. A PC in use shows a green message.
   If a PC crashes or restarts, paid time left comes back by itself when the PC is on again within 10 minutes. Time added with the PIN does not.
6. **Android**: With JDK 21, run `npm run android:sync`, then `gradlew assembleRelease` in `pisonet-dashboard/android`.

## Security Notes

- Customers must use a **standard** Windows account. An administrator account can always close the client or edit its settings.
- The `anon` key is public by design. Never put the owner key or the `service_role` key in the EXE, website or app.
- Back up `android/pisonet-release.keystore` and `android/keystore.properties` somewhere private. App updates need the same keystore.
