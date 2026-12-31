<img src="src/package/metadata/Icon256x256.png" width="96" alt="Antigravity Controller icon">

# Antigravity Controller

An unofficial Logi Actions SDK plugin that brings live [Antigravity](https://antigravity.google/) and Antigravity IDE
agent sessions to the **Logitech MX Creative Keypad** (macOS and Windows).

> Unofficial community plugin. Not affiliated with or endorsed by Google or Logitech.
> "Antigravity" and "Gemini" are trademarks of Google LLC.

## Features

- **Up to 16 session slots** – one live tile per project, with a status pill
  (Thinking, Permission, Choose, Complete, Stopped, Error, Idle) and a calm orange pulse while an agent works.
  Pressing a slot opens a folder with that session's details and controls.
- **Allow Once / Allow in Conversation / Deny** – answer permission requests without leaving your keyboard.
- **Choose** – shows when an agent asks you a question; press to jump to Antigravity and answer it there.
- **Next Waiting Session** – lights up when an agent waits for you; press to jump to it.
- **Stop / Resume** – stop running agents, then resume them with the same key.
- **New Conversation** and **Open Antigravity**.
- **Context** and **Tokens** – exact context window usage of the model in use, plus token counts.
- **5h / 7d limits** – usage and reset time for Gemini, Gemini 4 (weekly only) and third-party models (Claude, GPT).
- **Slot Order** – sticky slots, most recent activity first, or most recent status change first.

Works with both the Antigravity app and Antigravity IDE. Sessions of the Antigravity CLI can be shown too (macOS), see below.

## Requirements

- macOS, or Windows 10/11
- Logi Options+ with the Logi Plugin Service (version 6.0 or later)
- Logitech MX Creative Keypad
- Antigravity, Antigravity IDE and/or Antigravity CLI (macOS only)

### Permissions

**New Conversation** sends Antigravity's own shortcut (Cmd+Shift+L). macOS asks once to allow this:
*System Settings → Privacy & Security → Accessibility → enable "Logi Plugin Service"*.
On Windows it sends Ctrl+Shift+L and needs no extra permission.
All other actions work without extra permissions.

## Antigravity CLI (macOS)

Sessions of the [Antigravity CLI](https://antigravity.google/product/antigravity-cli) (`agy`) appear as "CLI: project" tiles with their
status (including a waiting permission request), context, tokens and limits. The plugin uses the CLI's documented
[status line](https://antigravity.google/docs/cli/statusline) for this, which has to be set up once:

1. Install the plugin and start `agy` once, then wait half a minute. The plugin puts its script into `~/.gemini/antigravity-cli/mx-keypad/`.
2. Add this to `~/.gemini/antigravity-cli/settings.json` inside the outer braces `{ }`, separated from other settings by a
   comma (create the file if it does not exist):

   ```json
   "statusLine": {
     "type": "command",
     "command": "~/.gemini/antigravity-cli/mx-keypad/statusline.sh",
     "stack_with_default": true
   }
   ```

3. Restart `agy`.

Already using your own status line? Keep it by passing its command to the script and leaving out `stack_with_default`:
`"command": "~/.gemini/antigravity-cli/mx-keypad/statusline.sh '~/my-statusline.sh'"`

CLI sessions are display only: Allow, Deny, Stop and Resume do not work for them, please answer in the terminal.
Pressing the tile's status key brings the terminal app to the front (not the exact tab). While the app or the IDE is running,
the limit keys show their account's limits. To remove it, delete the `statusLine` entry and the `mx-keypad` folder.

## Privacy

Everything stays on your computer. The plugin only talks to the Antigravity language servers running locally
(127.0.0.1) and reads Antigravity's local session folders. It sends no data to the internet and collects no analytics.
For the CLI, the last status of each session is stored in `~/.gemini/antigravity-cli/mx-keypad/sessions` without your email address,
readable only by you, and deleted 48 hours after the session ended.

## Known limitations

- Antigravity offers no public API for this. The plugin uses Antigravity's local interfaces, so an Antigravity
  update can break individual features until the plugin is updated.
- Antigravity cannot be asked to open one specific conversation from outside, so slot presses bring Antigravity to the front.

## Support

Found a bug or have a question? [Open an issue](https://github.com/DannyYoung21/logi-antigravity-plugin/issues)
or write to **dannylabs.studio@gmail.com**.

Please include your macOS or Windows version, Antigravity version (app or IDE), and what you pressed and expected.

## Building from source

Requires the .NET SDK and Logi Options+ (the build references `PluginApi.dll` from the Logi Plugin Service).

```bash
dotnet build -c Release src
logiplugintool pack bin/Release AntigravityController_1_4.lplug4
logiplugintool verify AntigravityController_1_4.lplug4
```

A Debug build registers the plugin with the Logi Plugin Service for development.

## Credits

Windows support by [Moloshow](https://github.com/Moloshow).

## License

[MIT](LICENSE) © 2026 Daniele Mazzotta

Use of the plugin is also subject to the [End User License Agreement](EULA.md).
