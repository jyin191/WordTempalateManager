# Word Template Manager

![icon](assets/icon80.png)

Manage Dynamics 365 / Dataverse **Word templates** without hand-fixing them in the web UI. Create them, keep their
embedded fields and relationships in sync with your schema, edit them in Word, and move them safely between
environments - with a backup before anything is overwritten or deleted. Available as an
[XrmToolBox](https://www.xrmtoolbox.com/) plugin (this repo), with a Power Platform Toolbox version planned in `/pptb`.

## Features

- **Load** every Word template in the connected environment; filter by name or table; see status, who created it and when it was modified.
- **Create** a template from blank (pick a table and related tables) or from an uploaded `.docx`. No need to click Load first.
- **Refresh metadata** - compare a template with current Dataverse metadata and regenerate its embedded fields and relationships.
- **Edit locally** in Word, then upload the changes (a banner tracks unsent edits).
- **Download / Upload / Copy / Delete** templates. Backups are saved before overwrite or delete.
- **Deploy check** - verify templates embedded type codes against another environment and repair mismatches.

## Install (XrmToolBox)

Once published, install from XrmToolBox's **Tool Library**. Until then, copy
`WordTemplateManager.dll` into `%APPDATA%\MscrmTools\XrmToolBox\Plugins` and restart XrmToolBox.

## Build

```
dotnet build WordTemplateManager -c Release
dotnet pack WordTemplateManager -c Release   # produces the NuGet package for XrmToolBox
```

## License

MIT
