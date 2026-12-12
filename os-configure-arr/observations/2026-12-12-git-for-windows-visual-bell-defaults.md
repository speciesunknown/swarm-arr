# Git for Windows ships "visual bell" defaults that flash the terminal

- `C:\Program Files\Git\etc\inputrc` sets `set bell-style visible`. On BEL, readline sends the terminal's flash (reverse-video) sequence, and Windows Terminal flashes the whole window **even when WT's `bellStyle` is `"none"`**, because it isn't a BEL by then.
- `C:\Program Files\Git\etc\vimrc` sets `set vb`. Same effect in vim.
- Override them at user level rather than editing Git's files, because Git updates overwrite those:
  - `~/.inputrc`: put `$include /etc/inputrc` first, because readline reads *only* `~/.inputrc` if it exists. Then `set bell-style none`.
  - `~/.vimrc`: creating it stops vim auto-loading `defaults.vim`. Restore that with `unlet! skip_defaults_vim` + `source $VIMRUNTIME/defaults.vim`, then `set visualbell t_vb=`.

Related change: `change-log/2026-12-12-disable-git-bash-visual-bell.md`
