-- 账本格式第 3 版：分别审计报价和分类的新增、修改和删除。查询版本：PRAGMA user_version;
-- 仅在空库中执行。版本号与 Store.SchemaVersion 同步，旧版和未来版本均不可覆盖。
PRAGMA user_version = 3;
-- 已有的表和触发器不会被覆盖：修改定义时要另写迁移（触发器可先 DROP 再 CREATE）。

-- 时间（insert_time、update_time、quote_time）都是 UTC 文本，格式 2026-12-26 05:37:58.925Z。

-- insert_time 记录首次写入，update_time 记录最近写入。
-- quote_time 是行情或手动录入时间，可以早于写入时间。

-- 交易流水。qty、price 用文本保存以保持小数精度，cents 是净额，fee 是手续费（均为美分）。
CREATE TABLE IF NOT EXISTS trades
(
    id          INTEGER PRIMARY KEY,
    day         TEXT,
    action      TEXT,
    symbol      TEXT,
    qty         TEXT,
    price       TEXT,
    cents       INTEGER,
    note        TEXT,
    source      TEXT,
    fee         INTEGER,
    insert_time TEXT NOT NULL,
    update_time TEXT NOT NULL
) STRICT;

CREATE INDEX IF NOT EXISTS history ON trades(symbol, day);

-- 每个代码的最新报价。
CREATE TABLE IF NOT EXISTS quotes
(
    symbol      TEXT PRIMARY KEY,
    price       TEXT,
    quote_time  TEXT NOT NULL,
    insert_time TEXT NOT NULL,
    update_time TEXT NOT NULL
) STRICT;

-- 历史收盘价，算月度和年度收益率用。day 是估值日（月末），source 是 Massive 或 手记。
CREATE TABLE IF NOT EXISTS closes
(
    symbol      TEXT NOT NULL,
    day         TEXT NOT NULL,
    price       TEXT NOT NULL,
    source      TEXT NOT NULL,
    insert_time TEXT NOT NULL,
    update_time TEXT NOT NULL,
    PRIMARY KEY (symbol, day)
) STRICT;

-- 用户手动指定的证券类别。
CREATE TABLE IF NOT EXISTS categories
(
    symbol      TEXT PRIMARY KEY,
    kind        TEXT NOT NULL,
    insert_time TEXT NOT NULL,
    update_time TEXT NOT NULL
) STRICT;

-- 操作记录。下面两个触发器禁止修改和删除它。
CREATE TABLE IF NOT EXISTS audit
(
    id          INTEGER PRIMARY KEY,
    action      TEXT NOT NULL,
    detail      TEXT NOT NULL,
    insert_time TEXT NOT NULL
) STRICT;

CREATE TRIGGER IF NOT EXISTS audit_no_update
    BEFORE
UPDATE ON audit
BEGIN
SELECT RAISE(ABORT, '审计记录不可修改');
END;

CREATE TRIGGER IF NOT EXISTS audit_no_delete
    BEFORE
DELETE
ON audit
BEGIN
SELECT RAISE(ABORT, '审计记录不可删除');
END;

-- 手记历史价格。删除时按被删记录的来源判断。
CREATE TRIGGER IF NOT EXISTS close_added
    AFTER INSERT ON closes
    WHEN NEW.source = '手记'
BEGIN
    INSERT INTO audit(insert_time, action, detail)
    VALUES (strftime('%Y-%m-%d %H:%M:%fZ', 'now'), '新增历史价格', NEW.symbol || ' ' || NEW.day || ' ' || NEW.price);
END;

CREATE TRIGGER IF NOT EXISTS close_changed
    AFTER UPDATE ON closes
    WHEN NEW.source = '手记' AND OLD.price <> NEW.price
BEGIN
    INSERT INTO audit(insert_time, action, detail)
    VALUES (strftime('%Y-%m-%d %H:%M:%fZ', 'now'), '修改历史价格',
            NEW.symbol || ' ' || NEW.day || ' ' || OLD.price || ' → ' || NEW.price);
END;

CREATE TRIGGER IF NOT EXISTS close_deleted
    AFTER DELETE ON closes
    WHEN OLD.source = '手记'
BEGIN
    INSERT INTO audit(insert_time, action, detail)
    VALUES (strftime('%Y-%m-%d %H:%M:%fZ', 'now'), '删除历史价格', OLD.symbol || ' ' || OLD.day || ' ' || OLD.price);
END;

-- 以下触发器在交易、报价、分类发生增删改时自动写操作记录。
CREATE TRIGGER IF NOT EXISTS trade_added
    AFTER INSERT ON trades
BEGIN
INSERT INTO audit(insert_time, action, detail)
VALUES (strftime('%Y-%m-%d %H:%M:%fZ', 'now'), '新增交易', '#' || NEW.id
    || ' ' || coalesce(NEW.day, '')
    || ' ' || coalesce(NEW.action, '')
    || ' ' || coalesce(NEW.symbol, '')
    || ' 数量 ' || coalesce(NEW.qty, '')
    || ' 价格 ' || coalesce(NEW.price, '')
    || ' 净额 ' || printf('%.2f', coalesce(NEW.cents, 0) / 100.0)
    || CASE WHEN NEW.fee IS NULL THEN '' ELSE ' 手续费 ' || printf('%.2f', NEW.fee / 100.0) END
    || ' 备注 ' || coalesce(NEW.note, '')
    || ' 来源 ' || coalesce(NEW.source, ''));
END;

CREATE TRIGGER IF NOT EXISTS trade_changed
    AFTER
UPDATE ON trades
BEGIN
INSERT INTO audit(insert_time, action, detail)
VALUES (strftime('%Y-%m-%d %H:%M:%fZ', 'now'), '修改交易', '#' || OLD.id
    || ' ' || coalesce(OLD.day, '')
    || ' ' || coalesce(OLD.action, '')
    || ' ' || coalesce(OLD.symbol, '')
    || ' 数量 ' || coalesce(OLD.qty, '')
    || ' 价格 ' || coalesce(OLD.price, '')
    || ' 净额 ' || printf('%.2f', coalesce(OLD.cents, 0) / 100.0)
    || CASE WHEN OLD.fee IS NULL THEN '' ELSE ' 手续费 ' || printf('%.2f', OLD.fee / 100.0) END
    || ' 备注 ' || coalesce(OLD.note, '')
    || ' 来源 ' || coalesce(OLD.source, '')
    || ' → ' || '#' || NEW.id
    || ' ' || coalesce(NEW.day, '')
    || ' ' || coalesce(NEW.action, '')
    || ' ' || coalesce(NEW.symbol, '')
    || ' 数量 ' || coalesce(NEW.qty, '')
    || ' 价格 ' || coalesce(NEW.price, '')
    || ' 净额 ' || printf('%.2f', coalesce(NEW.cents, 0) / 100.0)
    || CASE WHEN NEW.fee IS NULL THEN '' ELSE ' 手续费 ' || printf('%.2f', NEW.fee / 100.0) END
    || ' 备注 ' || coalesce(NEW.note, '')
    || ' 来源 ' || coalesce(NEW.source, ''));
END;

CREATE TRIGGER IF NOT EXISTS trade_deleted
    AFTER
DELETE
ON trades
BEGIN
INSERT INTO audit(insert_time, action, detail)
VALUES (strftime('%Y-%m-%d %H:%M:%fZ', 'now'), '删除交易', '#' || OLD.id
    || ' ' || coalesce(OLD.day, '')
    || ' ' || coalesce(OLD.action, '')
    || ' ' || coalesce(OLD.symbol, '')
    || ' 数量 ' || coalesce(OLD.qty, '')
    || ' 价格 ' || coalesce(OLD.price, '')
    || ' 净额 ' || printf('%.2f', coalesce(OLD.cents, 0) / 100.0)
    || CASE WHEN OLD.fee IS NULL THEN '' ELSE ' 手续费 ' || printf('%.2f', OLD.fee / 100.0) END
    || ' 备注 ' || coalesce(OLD.note, '')
    || ' 来源 ' || coalesce(OLD.source, ''));
END;

-- 行情时间可以单独刷新，只有价格变化才记录修改。
CREATE TRIGGER IF NOT EXISTS quote_added
    AFTER INSERT ON quotes
BEGIN
    INSERT INTO audit(insert_time, action, detail)
    VALUES (strftime('%Y-%m-%d %H:%M:%fZ', 'now'), '新增报价', NEW.symbol || ' ' || coalesce(NEW.price, ''));
END;

CREATE TRIGGER IF NOT EXISTS quote_changed
    AFTER UPDATE ON quotes
    WHEN OLD.price IS NOT NEW.price
BEGIN
    INSERT INTO audit(insert_time, action, detail)
    VALUES (strftime('%Y-%m-%d %H:%M:%fZ', 'now'), '修改报价',
            NEW.symbol || ' ' || coalesce(OLD.price, '') || ' → ' || coalesce(NEW.price, ''));
END;

CREATE TRIGGER IF NOT EXISTS quote_deleted
    AFTER DELETE ON quotes
BEGIN
    INSERT INTO audit(insert_time, action, detail)
    VALUES (strftime('%Y-%m-%d %H:%M:%fZ', 'now'), '删除报价', OLD.symbol || ' ' || coalesce(OLD.price, ''));
END;

CREATE TRIGGER IF NOT EXISTS category_added
    AFTER INSERT ON categories
BEGIN
    INSERT INTO audit(insert_time, action, detail)
    VALUES (strftime('%Y-%m-%d %H:%M:%fZ', 'now'), '新增分类', NEW.symbol || ' ' || NEW.kind);
END;

CREATE TRIGGER IF NOT EXISTS category_changed
    AFTER UPDATE ON categories
    WHEN OLD.kind <> NEW.kind
BEGIN
    INSERT INTO audit(insert_time, action, detail)
    VALUES (strftime('%Y-%m-%d %H:%M:%fZ', 'now'), '修改分类', NEW.symbol || ' ' || OLD.kind || ' → ' || NEW.kind);
END;

CREATE TRIGGER IF NOT EXISTS category_deleted
    AFTER DELETE ON categories
BEGIN
    INSERT INTO audit(insert_time, action, detail)
    VALUES (strftime('%Y-%m-%d %H:%M:%fZ', 'now'), '删除分类', OLD.symbol || ' ' || OLD.kind);
END;
