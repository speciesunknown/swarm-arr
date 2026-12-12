# Config locations and verification tricks on this machine

## Locations
- **Windows Terminal (Store install):** `%LOCALAPPDATA%\Packages\Microsoft.WindowsTerminal_8wekyb3d8bbwe\LocalState\settings.json`. `%LOCALAPPDATA%\Microsoft\Windows Terminal\` only holds `Fragments\`.
- **Git Bash** is the default WT profile: `"C:\Program Files\Git\bin\bash.exe" -li`, starting in `%USERPROFILE%`.
- **Git for Windows system config:** `C:\Program Files\Git\etc\` (`inputrc`, `vimrc`, `bash.bashrc`, `profile`).
- As of 2026-12-12 there was no `~/.bashrc` or `~/.bash_profile` in `C:\Users\speciesUnknown`.

## Verification tricks
- **Readline settings:** `bash -i -c 'bind -v | grep <name>'` starts a fresh interactive shell, so it reads `~/.inputrc`.
- **Vim settings:** neither `vim -es` nor `vim -E` with non-tty stdin loads any vimrc, so a check that way proves nothing. Simulate startup instead: `vim -E -u NONE -c 'source /etc/vimrc' -c 'source ~/.vimrc' -c 'redir! > file' -c 'set opt?' -c 'redir END' -c 'qa!' < /dev/null`
