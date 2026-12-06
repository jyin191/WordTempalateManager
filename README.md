# Word Template Manager

![icon](assets/icon80.png)

Edit Dynamics 365 / Dataverse **Word templates** in Word and keep them in sync with your data model. Refresh a
template's embedded fields and relationships after schema changes, create new ones from blank or a .docx, and
upload, copy or delete with an automatic backup. Available as an
[XrmToolBox](https://www.xrmtoolbox.com/) plugin (this repo), with a Power Platform Toolbox version planned in `/pptb`.

## Features

- **Load** every Word template in the connected environment; filter by name or table; see status, who created it and when it was modified.
- **Create** a template from blank (pick a table and related tables) or from an uploaded `.docx`. No need to click Load first.
- **Refresh metadata** - compare a template with current Dataverse metadata and regenerate its embedded fields and relationships.
- **Edit locally** in Word, then upload the changes (a banner tracks unsent edits).
- **Deploy** a template to another environment keeping the same ID, with the embedded entity type code set for the target.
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
