## 发布纪律

- 触发任何发布 workflow 前，先跑发布预检拿到 GO：`cd D:\Open-work\bots\preflight; .\preflight.ps1 -Workflow <workflow>.yml -Commit <sha>`；不要先 dispatch 再补报告。
- tag push 本身就会触发 workflow：打过 tag 就不要再补 `gh workflow run`，重复 run 白烧 macOS 构建额度。
- tag 打过就不可移动/删除：点错了（指向失败提交）只能换新号重打，不要 force-push 或删 tag。
- 能本地自证的就别烧 GHA（`bash -n`、`test_*.py`、`actionlint`、离线读产物）；单个修复不要单独 dispatch，随下一次出包一起生效。
- 包内断言在引擎二进制里搜 .NET 字符串必须按 UTF-16，别用 ASCII：`text-probe`、`src_script_layer` 这类串 ASCII 搜会误报 missing。
- 核验别人交来的构建产物（IPA 等）一律自己从文件重验，不要采信自报的体积/hash/符号数；每项给期望/实际/PASS|FAIL。
