"""从 WordPress 的 CSS 源文件里挑出选择器匹配的规则（只读数值，不抄进仓库）。python -I css-rules.py <file.css> <正则...>"""
import re, sys
sys.stdout.reconfigure(encoding='utf-8')
path, *pats = sys.argv[1:]
text = open(path, encoding='utf-8').read()
text = re.sub(r'/\*.*?\*/', '', text, flags=re.S)
regs = [re.compile(p) for p in pats]
# flatten one level of @media
def rules(t, prefix=''):
    i = 0
    while i < len(t):
        j = t.find('{', i)
        if j < 0: break
        sel = t[i:j].strip()
        depth = 1; k = j + 1
        while k < len(t) and depth:
            if t[k] == '{': depth += 1
            elif t[k] == '}': depth -= 1
            k += 1
        body = t[j+1:k-1]
        if sel.startswith('@'):
            yield from rules(body, prefix + sel + ' ')
        else:
            yield prefix, sel, body
        i = k
for prefix, sel, body in rules(text):
    flat = ' '.join(sel.split())
    if any(r.search(flat) for r in regs):
        b = ' '.join(x.strip() for x in body.strip().splitlines() if x.strip())
        print((prefix + '| ' if prefix else '') + flat + ' { ' + b + ' }')
