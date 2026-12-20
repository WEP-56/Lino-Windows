#!/usr/bin/env python3
"""Generate an offline bounded network-rule baseline from a pinned upstream checkout."""
from pathlib import Path
from collections import defaultdict
import gzip, hashlib, re, sys
SRC = Path(sys.argv[1]) / 'lino/Resources/AdBlock'
DEST = Path(__file__).resolve().parents[1] / 'src/Lino.Core/Privacy/DomainRules.txt.gz'
COSMETIC = DEST.with_name('CosmeticRules.txt.gz')
CATEGORIES = {'2': 1, '3': 2, '118': 2, '224': 4, '14': 8}
host = r'(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z](?:[a-z0-9-]{0,61}[a-z0-9])?'
# A scoped/URL-specific exception for a host means do NOT import a broader
# unconditional block of that host or an ancestor. Prefer under-blocking.
PINNED = {
    '2': 'deac8e0b254a2ed21362611b90eb667414a66f5ce89f066240393f95486321d9',
    '3': 'b2795eca204ae0847e6d14e0ab8409c6d0d12c69da071d69e18bac9402c26d75',
    '118': '996f0c10138c5e61050d073f646bfb55f44104e9c3e406f0dd3f998ac29313a2',
    '224': 'bf063226a75d60f870882780874b8bba720cddd8da8995eb6fc059ae55ffc0ff',
    '14': 'ac4fdb37ce8cf547a2adcbfb2728e86121a8f4c3a82a4cad3ad6a393d0fcde97',
}
# Only trust DNS-anchored rules with unambiguous resource/site scope. Nothing
# emitted below is executed as a pattern, program, header, or rewrite command.
anchor = re.compile(r'^(?P<allow>@@)?\|\|(?P<host>'+host+r')(?P<tail>(?=[\^/$:*?]|$).*)$', re.I)
other_exception = re.compile(r'^@@\|?https?://('+host+r')(?=[\^/$:*?]|$)', re.I)
path_pattern = re.compile(r"^/[a-zA-Z0-9!&'()+,.;=:_~%/@?*\-]*(?:[\^|])?$")
domain = re.compile(host+r'$')
types = {'script': 1, 'image': 2, 'stylesheet': 4, 'media': 8, 'font': 16,
         'xmlhttprequest': 32, 'ping': 64, 'object': 128}

def parse(tail):
    path, has_options, opts = tail.partition('$')
    if path == '^':
        path = ''
    elif not path_pattern.fullmatch(path) or len(path) > 768 or path.count('*') > 8:
        return None
    scope, kinds, party = '', 0, 0
    for option in (opts.lower().split(',') if has_options else ()):
        if option in types:
            kinds |= types[option]
        elif option in ('third-party', '~third-party') and not party:
            party = 2 if option == 'third-party' else 1
        elif option.startswith('domain=') and not scope:
            scope = option[7:]
            if not all(domain.fullmatch(d.removeprefix('~')) for d in scope.split('|')):
                return None
        else:
            return None
    # Numeric domain/kind modes are serialized separately from URL data.
    return path, kinds, scope, party

# Keep this grammar in sync with CosmeticRules.cs. Accept only a single
# qualified target with optional ordinary ancestors. Generic hides, pseudo
# selectors, declaration blocks, lists, escapes and scriptlets stay out.
cosmetic_rule = re.compile(r'^(.*?)(#@#|##)(.*)$')
tag = r'[A-Za-z][A-Za-z0-9-]*'
value = r'[-A-Za-z0-9_./:?&%=+#~@ ]+'
qualifier = rf'(?:[.#][A-Za-z_][A-Za-z0-9_-]*|\[[A-Za-z_][A-Za-z0-9_-]*[~|^$*]?="{value}"\])'
ancestor = rf'(?:{tag}{qualifier}*|{qualifier}+)'
ordinary_selector = re.compile(rf'(?:{ancestor}[ >])*(?:{tag})?{qualifier}+')
quoted = re.compile(r'''("[^"\r\n]*"|'[^'\r\n]*')''')

def canonical_selector(selector):
    if len(selector) > 120:
        return None
    # Normalize spacing and equivalent quotes for exact exception matching,
    # but preserve every byte of a quoted attribute value.
    parts = quoted.split(selector.strip(' '))
    for i, part in enumerate(parts):
        if i % 2:
            parts[i] = '"' + part[1:-1] + '"'
        else:
            parts[i] = re.sub(r' *> *', '>', re.sub(r' +', ' ', part))
    normalized = ''.join(parts)
    return normalized if ordinary_selector.fullmatch(normalized) else None

cosmetic_disables = re.compile(r'^@@\|\|('+host+r')\^\$.*\belemhide\b', re.I)
cosmetic, disabled_sites, global_exceptions = defaultdict(int), defaultdict(int), set()
rules, uncertain = defaultdict(int), set()
for index, mask in CATEGORIES.items():
    data = (SRC / f'{index}_optimized.txt.gz').read_bytes()
    digest = hashlib.sha256(data).hexdigest()
    if digest != PINNED[index]:
        raise SystemExit(f'{index}: source digest {digest} differs from pin')
    for line in gzip.decompress(data).decode('utf8').splitlines():
        if m := cosmetic_rule.fullmatch(line):
            raw, operation, selector = m.groups()
            if (selector := canonical_selector(selector)) is None:
                continue
            sites = raw.lower().split(',')
            allow = operation == '#@#'
            if any(not domain.fullmatch(site or '') for site in sites):
                # An exception outside our domain syntax may exempt additional
                # sites. Suppressing this selector everywhere keeps the subset conservative.
                if allow:
                    global_exceptions.add(selector)
                continue
            for site in sites:
                cosmetic[(site, selector, int(allow))] |= mask
        elif m := cosmetic_disables.match(line):
            disabled_sites[m[1].lower()] |= mask
        if m := anchor.fullmatch(line):
            name = m['host'].lower()
            # Scoped exceptions only protect the named host (not the whole
            # page); page-wide or unsupported options suppress its rules.
            compiled = parse(m['tail'])
            if compiled is None:
                if m['allow'] or 'badfilter' in m['tail'].partition('$')[2].lower().split(','):
                    uncertain.add(name)
            else:
                rules[(name, int(bool(m['allow'])), *compiled)] |= mask
        elif m := other_exception.match(line):
            uncertain.add(m[1].lower())
# Conservative near an unrepresentable exception: do not import a broader
# rule at its parent or any child. A valid representable scoped allow rule
# can coexist with broader blocks and wins when it matches.
ancestors = {'.'.join(p[i:]) for name in uncertain for p in [name.split('.')] for i in range(len(p)-1)}
def retained(name, allow):
    p = name.split('.')
    return allow or (name not in ancestors and not any('.'.join(p[i:]) in uncertain for i in range(1,len(p)-1)))

rows = [(name, allow, path, kinds, scope, party, mask)
        for (name, allow, path, kinds, scope, party), mask in sorted(rules.items()) if retained(name, allow)]
out = ''.join(f'{mask}\t{name}\t{allow}\t{path}\t{kinds}\t{scope}\t{party}\n'
              for name, allow, path, kinds, scope, party, mask in rows)
DEST.write_bytes(gzip.compress(out.encode('ascii'), compresslevel=9, mtime=0))
print('hosts',len({r[0] for r in rows}),'rules',len(rows),
      'exceptions',sum(r[1] for r in rows),'nonhost',sum(bool(r[2] or r[3] or r[4] or r[5]) for r in rows),'bytes',DEST.stat().st_size)
# Store site disable rows first. Selectors are case-sensitive unlike hosts.
styles = [(site, selector, allow, mask)
          for (site, selector, allow), mask in sorted(cosmetic.items())
          if selector not in global_exceptions]
css = ''.join(f'{mask}\t{site}\t2\t\n' for site, mask in sorted(disabled_sites.items()))
css += ''.join(f'{mask}\t{site}\t{allow}\t{selector}\n' for site, selector, allow, mask in styles)
COSMETIC.write_bytes(gzip.compress(css.encode('ascii'), compresslevel=9, mtime=0))
print('cosmetic',len(styles),'exceptions',sum(x[2] for x in styles),'site disable',len(disabled_sites),'bytes',COSMETIC.stat().st_size)
