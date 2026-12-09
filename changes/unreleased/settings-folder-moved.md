---
type: changed
---
Settings now live in the CheeseSolutions folder (`CheeseHub/CheeseGit` in the usual config folder) and move there by themselves on the first start.

Windows: `%APPDATA%\CheeseHub\CheeseGit`; Linux: `~/.config/CheeseHub/CheeseGit`; macOS:
`~/Library/Application Support/CheeseHub/CheeseGit`. A settings file that cannot be read is kept as
`settings.json.broken` instead of being overwritten.
