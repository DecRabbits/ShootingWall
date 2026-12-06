# -*- coding: utf-8 -*-
"""
ShootingWall 发布打包脚本（发布纪律的执行者）

纪律：发布目录 = 游戏实际加载的东西，一个字节都不多。
  白名单（发布物，游戏加载）：
    About/  Defs/  Languages/  Textures/  Sounds/  1.7/
    Assets.zip + .fingerprint/.roles/.stamps（Waylith 资产包三件套）
  黑名单（开发者产物，绝不进发布包）：
    Source/（含 obj 编译缓存）  AoE3_sentry_tower/（素材原件）
    generated-images/（AI 底图）  .workbuddy/（工作数据/备份）
    Assets.zip 系列之外的一切散文件

用法：python pack_release.py [输出目录]
默认输出：E:\\RimMod\\ShootingWall_release（整目录重建，可重复执行）
"""
import os
import shutil
import sys

SRC = os.path.dirname(os.path.abspath(__file__))
DEFAULT_OUT = os.path.join(os.path.dirname(SRC), "ShootingWall_release")

WHITELIST_DIRS = ["About", "Defs", "Languages", "Textures", "Sounds", "1.7"]
WHITELIST_FILES = ["Assets.zip", "Assets.zip.fingerprint", "Assets.zip.roles", "Assets.zip.stamps"]
MARKER = ".pack_release"

def main():
    out = os.path.abspath(sys.argv[1]) if len(sys.argv) > 1 else DEFAULT_OUT
    if os.path.exists(out) and os.path.isfile(os.path.join(out, MARKER)):
        shutil.rmtree(out)  # 只删自己生成过的目录（有 marker 防误删）
    elif os.path.exists(out):
        sys.exit(f"拒绝操作：{out} 存在但不是本脚本生成的目录")

    copied = []
    for d in WHITELIST_DIRS:
        src = os.path.join(SRC, d)
        if not os.path.isdir(src):
            sys.exit(f"白名单目录缺失：{src}")
        shutil.copytree(src, os.path.join(out, d))
        copied.append(d)
    for f in WHITELIST_FILES:
        src = os.path.join(SRC, f)
        if not os.path.isfile(src):
            sys.exit(f"白名单文件缺失：{src}")
        shutil.copy2(src, os.path.join(out, f))
        copied.append(f)
    open(os.path.join(out, MARKER), "w").close()

    size = sum(os.path.getsize(os.path.join(r, f))
               for r, _, fs in os.walk(out) for f in fs)
    print(f"发布包已生成：{out}")
    print(f"内容：{', '.join(sorted(copied))}")
    print(f"体积：{size/1048576:.1f} MB（源树 12.3 MB，其中 ~5 MB 开发者产物已剔除）")

if __name__ == "__main__":
    main()
