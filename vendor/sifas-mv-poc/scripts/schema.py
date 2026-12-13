import sqlite3, sys
for p in sys.argv[1:]:
    c = sqlite3.connect(f"file:{p}?mode=ro", uri=True)
    print("=====", p)
    for (name,) in c.execute("select name from sqlite_master where type='table' order by name"):
        n = c.execute(f'select count(*) from "{name}"').fetchone()[0]
        cols = [r[1] for r in c.execute(f'pragma table_info("{name}")')]
        print(f"{name} [{n}]: {','.join(cols)[:160]}")
