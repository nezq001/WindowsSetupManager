# Windows integrity diagnostics

Open Diagnostics or Repair. Run Winquora as administrator to use the detailed Windows integrity panel. Each diagnostic action requires explicit confirmation. Windows may record component-store flags and diagnostic logs during checks.

## Component store

- **Check DISM flags** requests Windows' recorded corruption flags. The report distinguishes a clear recorded flag, repairable or non-repairable corruption, and an unavailable or cancelled observation.
- **Full DISM scan** invokes the online Windows component-store scan. Native progress reports only values returned by DISM. Cancellation signals the native event and waits for the provider's result. In stages where cancellation cannot be honored, Windows may finish the check and return a valid result.

The engine loads the exact System32 DISM library using restricted DLL search flags, initializes it and opens the fixed online-image token. It checks each HRESULT separately and closes the session and DISM lifecycle. A confirmed state comes from an exact successful check and recognized native state enumeration. If shutdown fails, the result distinguishes the lifecycle failure and future sessions remain blocked until application restart. Both modes use the diagnostic API, and full scanning can update recorded corruption flags. The separate existing Windows repair commands require their own review and approval.

## Protected system files

**SFC /verifyonly** starts the verified System32 `sfc.exe` with the fixed verification-only argument. The application captures bounded standard output and errors, waits up to 15 minutes and reports the exact process outcome and exit code. The localized integrity message comes from Windows. When cancellation or timeout stops the owned process, Windows' internal servicing diagnostics may continue. The report shows whether process exit and capture completion were confirmed.

Detailed DISM and SFC operations share an in-app running state. The panel disables concurrent repair commands and preserves the last completed report when switching pages. Application close requests cancellation and waits for native cleanup. Normal-user sessions retain the existing explicit elevated Windows command actions.

If termination of the owned SFC process cannot be confirmed, subsequent integrity and repair commands are blocked for that Winquora session. Review the remaining process in Windows and restart Winquora after it finishes.

The isolated tests inject diagnostic API and process results. Native DISM and SFC checks are executed only in guarded disposable hosted Windows during development. Both are required for release publication in addition to the existing x64 native cleanup, service and Windows 11 System Restore gates.

Microsoft documentation

- [DismCheckImageHealth](https://learn.microsoft.com/en-us/windows-hardware/manufacture/desktop/dism/dismcheckimagehealth-function?view=windows-11)
- [DismInitialize](https://learn.microsoft.com/en-us/windows-hardware/manufacture/desktop/dism/disminitialize-function?view=windows-11)
- [DismOpenSession](https://learn.microsoft.com/en-us/windows-hardware/manufacture/desktop/dism/dismopensession-function?view=windows-11)
- [SFC options](https://learn.microsoft.com/en-us/windows-server/administration/windows-commands/sfc)
