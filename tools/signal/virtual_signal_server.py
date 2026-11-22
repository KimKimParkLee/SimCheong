"""A-32: 가상 신호 API 서버.

전국 통합 실시간 신호 API(행정안전부 한국지역정보개발원, data.go.kr 15157604, apis.data.go.kr/B551982/rti)와
같은 경로·같은 응답 모양으로 "전주 가상 신호"를 준다. 전주는 11/21 기준 전국 API에 없다(서울·제주·울산만).

신호 값은 Assets/Resources/Maps/signals_jeonju.json(앱과 같은 파일)에서 읽는다.
횡단보도마다 주기·초록불·깜빡임 길이와 초록불이 켜진 한 시각을 적어 두면, 그 뒤로 주기마다 반복된다고 보고 계산한다.
앱(VirtualSignal.StateAt)과 같은 계산이다.

    python tools/signal/virtual_signal_server.py --port 8080
    GET /B551982/rti/tl_drct_info?pageNo=1&numOfRows=100&type=json      신호 잔여시간 (전국 API와 같은 모양)
    GET /B551982/rti/crsrd_map_info?pageNo=1&numOfRows=100&type=json    교차로 위치
    &at=2026-11-22T14:00:30   (시험용) 이 한국 시각 기준으로 계산

남은 시간은 전국 API 실제 응답처럼 1/1000초 단위 문자열이다(명세의 "센티초"와 다르다, docs/A-32 참고).
serviceKey는 받기만 하고 보지 않는다. 표준 라이브러리만 쓴다.
"""
import argparse
import json
import os
from datetime import datetime, timedelta, timezone
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import parse_qs, urlparse

KST = timezone(timedelta(hours=9))
DIRECTIONS = ["nt", "et", "st", "wt", "ne", "se", "sw", "nw"]
SIGNALS = ["Bs", "Bc", "Lt", "Pd", "St", "Ut"]  # 버스, 자전거, 좌회전, 보행, 직진, 유턴
DEFAULT_PLAN = os.path.join(os.path.dirname(__file__), "..", "..", "Assets", "Resources", "Maps", "signals_jeonju.json")

GREEN = "protected-Movement-Allowed"
FLASH = "protected-clearance"
RED = "stop-And-Remain"


def load_plan(path):
    with open(path, encoding="utf-8-sig") as f:
        return json.load(f)


def green_start(c):
    try:
        return datetime.strptime(c["greenStartKst"].strip(), "%Y-%m-%d %H:%M:%S").replace(tzinfo=KST)
    except (KeyError, ValueError, AttributeError):
        return None


def is_valid(c):
    try:
        cycle, green, flash = float(c["cycleSec"]), float(c["greenSec"]), float(c["flashSec"])
    except (KeyError, TypeError, ValueError):
        return False
    return cycle > 0 and green > 0 and flash >= 0 and green + flash < cycle and green_start(c) is not None


def state_at(c, now):
    """(상태 이름, 남은 초). 앱 VirtualSignal.StateAt과 같은 계산."""
    cycle, green, flash = float(c["cycleSec"]), float(c["greenSec"]), float(c["flashSec"])
    t = (now - green_start(c)).total_seconds() % cycle
    walk = green + flash
    if t < green:
        return GREEN, walk - t
    if t < walk:
        return FLASH, walk - t
    return RED, cycle - t


def empty_item(plan, c):
    item = {"stdgCd": plan.get("stdgCd", ""), "lclgvNm": plan.get("lclgvNm", ""), "crsrdId": c["crsrdId"],
            "regId": "virtual"}
    for d in DIRECTIONS:
        for s in SIGNALS:
            item[f"{d}{s}sgRmndCs"] = ""
            item[f"{d}{s}sgSttsNm"] = ""
    return item


def tl_drct_items(plan, now):
    items = []
    for c in plan.get("crossings", []):
        # 측정 안 한 횡단보도는 색을 주지 않는다(앱도 말하지 않는다)
        if not c.get("measured") or not is_valid(c):
            continue
        item = empty_item(plan, c)
        name, remaining = state_at(c, now)
        d = c.get("drct", "nt")
        item[f"{d}PdsgSttsNm"] = name
        item[f"{d}PdsgRmndCs"] = str(int(round(remaining * 1000)))
        item["regDt"] = now.strftime("%Y-%m-%d %H:%M:%S")
        item["totDt"] = now.strftime("%Y%m%d%H%M%S")
        items.append(item)
    return items


def crsrd_items(plan):
    return [{"stdgCd": plan.get("stdgCd", ""), "lclgvNm": plan.get("lclgvNm", ""), "crsrdId": c["crsrdId"],
             "crsrdNm": c.get("name", ""), "mapCtptIntLat": f"{c['lat']:.10f}", "mapCtptIntLot": f"{c['lon']:.10f}",
             "laneWdth": "", "lmtSpdTypeNm": "", "lmtSpd": "", "crsrdEngNm": "", "regId": "virtual"}
            for c in plan.get("crossings", [])]


def page(items, query, service):
    page_no = max(1, int(query.get("pageNo", ["1"])[0] or 1))
    rows = max(1, int(query.get("numOfRows", ["10"])[0] or 10))
    chunk = items[(page_no - 1) * rows: page_no * rows]
    return {"header": {"resultCode": "K0", "resultMsg": "NORMAL_SERVICE", "service": service},
            "body": {"totalCount": len(items), "pageNo": page_no, "numOfRows": rows, "items": {"item": chunk}}}


def make_handler(plan_path):
    class Handler(BaseHTTPRequestHandler):
        def do_GET(self):
            url = urlparse(self.path)
            query = parse_qs(url.query)
            plan = load_plan(plan_path)  # 값을 고치면 서버를 다시 켜지 않아도 바로 반영
            now = datetime.now(KST)
            if "at" in query:
                now = datetime.fromisoformat(query["at"][0]).replace(tzinfo=KST)
            if url.path.endswith("/tl_drct_info"):
                body = page(tl_drct_items(plan, now), query, "virtual-tl_drct_info")
            elif url.path.endswith("/crsrd_map_info"):
                body = page(crsrd_items(plan), query, "virtual-crsrd_map_info")
            else:
                self.send_error(404, "use /B551982/rti/tl_drct_info or /B551982/rti/crsrd_map_info")
                return
            data = json.dumps(body, ensure_ascii=False).encode("utf-8")
            self.send_response(200)
            self.send_header("Content-Type", "application/json; charset=utf-8")
            self.send_header("Content-Length", str(len(data)))
            self.end_headers()
            self.wfile.write(data)

        def log_message(self, fmt, *args):
            print("[virtual-signal]", self.address_string(), fmt % args)

    return Handler


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--plan", default=DEFAULT_PLAN)
    ap.add_argument("--host", default="0.0.0.0")
    ap.add_argument("--port", type=int, default=8080)
    ap.add_argument("--print-at", help="서버를 켜지 않고 이 한국 시각(예: 2026-11-22T14:00:30)의 tl_drct_info를 출력")
    args = ap.parse_args()
    if args.print_at:
        plan = load_plan(args.plan)
        now = datetime.fromisoformat(args.print_at).replace(tzinfo=KST)
        print(json.dumps(page(tl_drct_items(plan, now), {}, "virtual-tl_drct_info"), ensure_ascii=False))
        return
    server = ThreadingHTTPServer((args.host, args.port), make_handler(os.path.abspath(args.plan)))
    print(f"[virtual-signal] http://{args.host}:{args.port}/B551982/rti/tl_drct_info  (plan {os.path.abspath(args.plan)})")
    server.serve_forever()


if __name__ == "__main__":
    main()
