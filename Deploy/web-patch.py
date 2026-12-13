# -*- coding: utf-8 -*-
"""Пакет обновления веба: только файлы, которые отличаются от сборки на сервере.

    python Deploy/web-patch.py <publish\\web-старый> <publish\\web-новый>

Сравнивает две публикации по содержимому (md5), а не по датам: файл, пересобранный без изменений, в пакет
не попадает (сборка детерминированная). Кладёт рядом с новой публикацией patch-<старый>-<новый>.zip и печатает
список. Конфиги сервера (FogSoft.Web.dll.config, appsettings*.json, App.config) не кладёт никогда. Файлы,
которых в новой сборке нет, печатает отдельно: их на сервере удаляют руками (пакет их не удалит).
Порядок наката — Deploy/web-deploy.md, п. 4.
"""
import hashlib
import os
import sys
import zipfile

CONFIGS = {'fogsoft.web.dll.config', 'appsettings.json', 'appsettings.development.json', 'app.config'}


def tree(root):
    files = {}
    for folder, _, names in os.walk(root):
        for name in names:
            path = os.path.join(folder, name)
            with open(path, 'rb') as f:
                files[os.path.relpath(path, root)] = hashlib.md5(f.read()).hexdigest()
    return files


def main():
    if not sys.stdout.isatty():
        sys.stdout.reconfigure(encoding='utf-8')  # в консоль Windows и так пишется верно, в конвейер — cp1251
    if len(sys.argv) != 3:
        sys.exit(__doc__)
    old, new = (os.path.normpath(a) for a in sys.argv[1:])
    a, b = tree(old), tree(new)
    changed = sorted(k for k in b if a.get(k) != b[k] and k.lower() not in CONFIGS)
    removed = sorted(k for k in a if k not in b and k.lower() not in CONFIGS)
    if not changed:
        sys.exit('Сборки совпадают, пакет не нужен.')

    name = 'patch-%s-%s.zip' % (os.path.basename(old).replace('web-', ''), os.path.basename(new).replace('web-', ''))
    target = os.path.join(os.path.dirname(new), name)
    with zipfile.ZipFile(target, 'w', zipfile.ZIP_DEFLATED) as z:
        for k in changed:
            z.write(os.path.join(new, k), k)

    for k in changed:
        print('%-4s %8d КБ  %s' % ('new' if k not in a else 'chg', os.path.getsize(os.path.join(new, k)) // 1024, k))
    print('%s: %d файлов из %d, %d КБ' % (target, len(changed), len(b), os.path.getsize(target) // 1024))
    if any(k.lower().startswith(('coreclr', 'system.private.corelib')) for k in changed):
        print('В пакете среда .NET: на машине разработчика обновился SDK. Это нормально, пакет просто больше.')
    if removed:
        print('Удалить на сервере руками (в новой сборке их нет):')
        for k in removed:
            print('     ' + k)


if __name__ == '__main__':
    main()
