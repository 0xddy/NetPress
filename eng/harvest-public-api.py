"""把构建错误 RS0016 里的公开成员名抄进 PublicAPI.Unshipped.txt，循环到 RS0016 清零。

dotnet format 的 RS0016 修复器一次只写一部分（源生成器的成员它根本写不了），这个脚本直接从构建输出里抄。
用法：python -I eng/harvest-public-api.py src/NetPress.Sdk/NetPress.Sdk.csproj
"""
import pathlib
import re
import subprocess
import sys

project = pathlib.Path(sys.argv[1])
unshipped = project.parent / "PublicAPI.Unshipped.txt"
pattern = re.compile(r"RS0016: [^“]*“([^”]+)”")
for round_ in range(8):
    out = subprocess.run(["dotnet", "build", str(project), "-nologo", "-v", "q"], capture_output=True, text=True, encoding="utf-8", errors="replace", check=False)
    text = out.stdout + out.stderr
    symbols = sorted(set(pattern.findall(text)))
    others = sorted(set(line.strip() for line in text.splitlines() if "error" in line and "RS0016" not in line))
    if not symbols:
        print(f"RS0016 清零；其他错误 {len(others)} 条")
        for line in others[:30]:
            print(line[:220])
        sys.exit(1 if others else 0)
    existing = unshipped.read_text(encoding="utf-8-sig").splitlines()
    have = set(line.strip() for line in existing)
    new = [s for s in symbols if s not in have]
    with unshipped.open("a", encoding="utf-8", newline="\n") as f:
        if existing and existing[-1].strip() != "":
            f.write("\n")
        for s in new:
            f.write(s + "\n")
    print(f"第 {round_ + 1} 轮：登记 {len(new)} 个")
