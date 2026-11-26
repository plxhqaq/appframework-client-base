# gmm_helper.py
# 通用 Python 算子脚本（阈值分离）。核心逻辑逐行移植自老程序 CommonDisplacementForceTest.Utils
# 的 gmm_helper.py（GaussianMixture n_components=2 / covariance_type='full' / random_state=0，
# threshold = (means[0]+means[1])/2），以保证拐点结果与老程序一致。
#
# 调用协议（由 C# PythonOperatorRunner 通过 stdin/stdout 单行 JSON 驱动）：
#   请求：{"function": "separate_by_gmm", "args": {"values": [...]}}
#   响应：{"ok": true, "result": <float>}  或  {"ok": false, "error": "<msg>"}
# 进程可复用：同一个进程内可连续处理多行请求（C# 侧保持 stdin 不关，见 PythonWorker）。

import sys
import json

import numpy as np
from sklearn.mixture import GaussianMixture


def separate_by_gmm(values):
    arr = np.asarray(values, dtype=float)

    data = arr.reshape(-1, 1)

    gmm = GaussianMixture(
        n_components=2,
        covariance_type='full',
        random_state=0
    )

    gmm.fit(data)

    means = gmm.means_.flatten()

    threshold = (means[0] + means[1]) / 2

    return float(threshold)


_FUNCTIONS = {
    "separate_by_gmm": separate_by_gmm,
}


def main():
    # 逐行处理：C# 侧的常驻工作进程（PythonWorker）复用同一个进程发多次请求，
    # 避免每次调用都重新 import numpy/sklearn（单次冷启动 1~2 s，一条明细几个拐点项就是几次）。
    # 向后兼容：旧调用方式（写一行 → 关 stdin）会读到 EOF 后自然退出，行为与原来完全一致。
    for line in sys.stdin:
        if not line.strip():
            continue

        try:
            request = json.loads(line)
            function_name = request.get("function")
            args = request.get("args") or {}

            function = _FUNCTIONS.get(function_name)
            if function is None:
                raise KeyError("unknown function: {}".format(function_name))

            result = function(**args)
            response = {"ok": True, "result": result}
        except Exception as exc:  # noqa: BLE001 - 顶层兜底，错误经协议回传
            response = {"ok": False, "error": str(exc)}

        sys.stdout.write(json.dumps(response))
        sys.stdout.write("\n")
        sys.stdout.flush()


if __name__ == "__main__":
    main()
