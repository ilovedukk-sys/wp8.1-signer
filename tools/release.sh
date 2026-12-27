#!/bin/bash
# Создаёт черновик релиза для версии из App.csproj или кладёт в уже созданный черновик новую сборку.
# Опубликованный релиз не трогает. Запускается в GitHub Actions: tools/release.sh wp81-signer.exe
set -euo pipefail
version=$(grep -oP '<Version>\K\d+\.\d+' src/App/App.csproj)
tag="v$version"

state=$(gh release list --limit 100 --json tagName,isDraft --jq ".[] | select(.tagName == \"$tag\") | .isDraft")
case "$state" in
false)
    echo "Версия $version уже опубликована. Чтобы выпустить следующую, поменяйте номер"
    ;;
true)
    gh release upload "$tag" "$1" --clobber
    gh release edit "$tag" --draft --target "$GITHUB_SHA"
    ;;
*)
    notes=$(awk -v title="## $version" '$0 == title { found = 1; next } /^## / { found = 0 } found' CHANGELOG.md)
    [ -n "$notes" ] || { echo "::error::В CHANGELOG.md нет раздела $version"; exit 1; }
    gh release create "$tag" "$1" --draft --target "$GITHUB_SHA" --title "Подпись WP 8.1, версия $version" --notes "$notes"
    ;;
esac
