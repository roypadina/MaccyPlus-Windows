# The lines of the maccyplus-clipboard skill for Git Bash.
M="$(cygpath -u "$LOCALAPPDATA")/Programs/MaccyPlus/bin/maccyplus.exe"
export MSYS2_ARG_CONV_EXCL='*'
ID="${CLAUDE_CODE_SESSION_ID:-$CODEX_THREAD_ID}"
L="$(basename "$PWD")${ID:+·${ID:0:8}}"
"$M" history add --label "$L" --note "/api/orders → prod (read-only)." <<'EOF'
SELECT "שלום"
FROM orders WHERE note = "open";
EOF
