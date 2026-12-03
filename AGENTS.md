## 发布纪律

- 触发任何发布 workflow 前，先跑发布预检拿到 GO：`cd D:\Open-work\bots\preflight; .\preflight.ps1 -Workflow <workflow>.yml -Commit <sha>`；不要先 dispatch 再补报告。
- tag push 本身就会触发 workflow：打过 tag 就不要再补 `gh workflow run`，重复 run 白烧 macOS 构建额度。
- 能本地自证的就别烧 GHA（`bash -n`、`test_*.py`、`actionlint`、离线读产物）；单个修复不要单独 dispatch，随下一次出包一起生效。
