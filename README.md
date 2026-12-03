# QuickCalc

Puts calculator answers back into the Windows 10 search panel.

![Windows search showing 1,250 × 12 = 15000 in its right-hand pane](docs/screenshot.png)

Press the Windows key, type `45*12`, and the right-hand pane of the search panel shows
`45 × 12 =` and `540`. It runs in the background with no window and no tray icon, and
does not need web search turned on.

## Using it

- Type a calculation in the normal Windows search box. Anything that is not a
  calculation (an app name, a plain number) is left alone.
- Select the equation or the answer with the mouse and press Ctrl+C, or right-click
  either one to copy it. Double-click selects the whole line.
- The **Copy** row under the answer copies the whole answer in one click.
- The answer is shown without thousands separators, so it pastes as a clean number.

What it understands: `+ - * / ^`, parentheses, `%` (`20% of 150`, `200 + 10%`),
`sqrt cbrt abs exp ln log sin cos tan asin acos atan round floor ceil`, `5!`, `pi`, `e`,
`1,000 * 3`, `$19.99 * 3`, `2(3+4)`, `10 mod 3`, and `ans` for the last copied answer.
Trig functions use radians.

## Requirements

- Windows 10 (built and tested on 22H2, build 19045, dark mode, 100% display scaling).
- Nothing to download: it is compiled with the C# compiler that ships with Windows.
- Admin rights once, for the install.

Not tested: light mode, other display scaling levels, Windows 11. On Windows 11 the
answer is shown beside the search panel instead of inside it, and may not look right.

## Install

Open PowerShell in this folder and run:

```powershell
powershell -ExecutionPolicy Bypass -File .\install-inside.ps1
```

**Read this before you run it.** Windows only lets a program draw on top of the search
panel if it is signed by a certificate the PC trusts and lives in Program Files. So the
script:

1. compiles `QuickCalc.cs` + `AnswerPane.cs`
2. creates a self-signed certificate ("QuickCalc Local Signing"), signs the program
   with it, then deletes the certificate's private key so nothing else can ever be
   signed with it
3. asks for admin rights (one UAC prompt) to add that certificate to this PC's trusted
   root certificates and copy the program to `C:\Program Files\QuickCalc`
4. sets it to start when you sign in (`HKCU\...\Run`, value `QuickCalc`) and starts it

Adding a trusted root certificate is a real security change. Only do it with source
code you have read or trust. The signed `.exe` from one PC will not work on another;
each PC has to run the install itself.

Add `-WebSearchOff` to also turn off web results in Windows search for your account.

If you would rather not trust a certificate, run `build.ps1` instead and start
`%LOCALAPPDATA%\QuickCalc\QuickCalc.exe` yourself. That copy needs no admin rights and
shows the answer in a small box beside the search panel instead of inside it.

## Remove

```powershell
powershell -ExecutionPolicy Bypass -File .\uninstall-inside.ps1
```

This removes the Program Files copy and the trusted certificate. If a plain copy from
`build.ps1` exists, startup is pointed back at that one (answer beside the panel);
delete `%LOCALAPPDATA%\QuickCalc` and the `QuickCalc` value under
`HKCU\Software\Microsoft\Windows\CurrentVersion\Run` to remove it completely.

If you turned web results off with `-WebSearchOff`, they stay off; to turn them back
on, delete `DisableSearchBoxSuggestions` under
`HKCU\Software\Policies\Microsoft\Windows\Explorer` (needs admin).

To stop it without removing it, end `QuickCalc.exe` in Task Manager.

## How it works

- A background thread checks a few times a second whether the search panel is the
  active window. Only while it is, QuickCalc reads the search box's text through
  Windows UI Automation (the same interface screen readers use).
- If the text is a calculation, a borderless always-on-top window is placed exactly
  over the panel's right-hand pane. It never takes keyboard focus, so typing stays in
  the search box.
- Because the keyboard stays with the search box, Ctrl+C is taken over only while
  something in the pane is selected.
- It reads nothing but the search box, sends nothing anywhere, and keeps no history.

## Known limits

- While a calculation is typed, the pane covers the normal preview of whatever file or
  app Windows picked as the best match. The results list on the left still works.
- The pane's position uses the Windows 10 panel's measurements. If a Windows update
  changes that layout, the answer may sit in the wrong place until the numbers in
  `AnswerPane.cs` (`ShowAnswer`) are updated.
- Automated tests cannot click the installed copy (Windows blocks simulated mouse input
  to UI-access programs). To test mouse behaviour, build with `build.ps1` and run that
  copy with `--test`; it can run alongside the installed one.

## Troubleshooting

Create an empty file named `debug.on` in `%LOCALAPPDATA%\QuickCalc`, open search and
type a calculation, then read `debug.log` in the same folder. Delete `debug.on` when
done: the log records what you type into search while it is on.

## Files

| File | What it is |
| --- | --- |
| `QuickCalc.cs` | Math engine, search-box reader, program entry point |
| `AnswerPane.cs` | The pane drawn in the search panel, selection and copying |
| `QuickCalc.manifest` | Requests UI access (used by the signed build only) |
| `build.ps1` | Builds the plain copy (answer beside the panel, no admin) |
| `install-inside.ps1` | Builds, signs and installs the copy that draws inside the panel |
| `uninstall-inside.ps1` | Removes that copy and its certificate |

## License

MIT. See [LICENSE](LICENSE).
