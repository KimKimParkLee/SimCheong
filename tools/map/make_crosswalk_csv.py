"""A-24: 오픈스트리트맵(Overpass) 횡단보도 지점 JSON을 앱이 읽는 작은 CSV로 바꾼다.

사용:
  python -I make_crosswalk_csv.py <overpass JSON> <출력 CSV>
  예) python -I make_crosswalk_csv.py Z:\\datasets\\crosswalk_geo\\osm_jbnu_4000m.json ..\\..\\Assets\\Resources\\Maps\\crosswalks_jeonju.csv

JSON 받는 법 (Overpass API, 전북대 반경 4km의 highway=crossing 지점):
  [out:json][timeout:60];node["highway"="crossing"](around:4000,35.8469,127.1294);out body;
  를 https://overpass-api.de/api/interpreter 에 data=... 로 POST 한다.

출력: 줄마다 "위도,경도,종류". 종류는 s=신호등 있음, u=신호등 없음, m=표시만 있음(신호 여부 모름).
  - crossing=unmarked(표시 없는 건널목)와 crossing=no는 뺀다. 카메라로도 안 보이고 안내할 것이 아니다.
  - 좌표는 소수 6자리(약 0.1m)까지만 남긴다.

출처 표기: © OpenStreetMap contributors, ODbL 1.0 (https://www.openstreetmap.org/copyright)
받은 JSON은 믿지 않는 데이터로 다룬다. 이 스크립트는 값만 읽는다.
"""
import json
import sys

src, dst = sys.argv[1], sys.argv[2]
with open(src, encoding="utf-8") as f:
    data = json.load(f)

rows, skipped = [], 0
for element in data.get("elements", []):
    if element.get("type") != "node" or "lat" not in element or "lon" not in element:
        continue
    tags = element.get("tags", {})
    crossing = tags.get("crossing", "")
    signals = tags.get("crossing:signals", "")
    if crossing in ("unmarked", "no"):
        skipped += 1
        continue
    if crossing == "traffic_signals" or signals == "yes":
        kind = "s"
    elif crossing == "uncontrolled" or signals == "no":
        kind = "u"
    else:
        kind = "m"
    rows.append((round(float(element["lat"]), 6), round(float(element["lon"]), 6), kind))

rows.sort()
stamp = data.get("osm3s", {}).get("timestamp_osm_base", "")
with open(dst, "w", encoding="utf-8", newline="\n") as f:
    f.write("# 위도,경도,종류(s=신호등 있음,u=신호등 없음,m=표시만 있음)\n")
    f.write(f"# 출처: (c) OpenStreetMap contributors, ODbL 1.0. 기준 시각 {stamp}\n")
    for lat, lon, kind in rows:
        f.write(f"{lat:.6f},{lon:.6f},{kind}\n")

counts = {k: sum(1 for r in rows if r[2] == k) for k in "sum"}
print(f"횡단보도 {len(rows)}개 저장 (신호등 있음 {counts['s']}, 없음 {counts['u']}, 표시만 {counts['m']}), 뺀 것 {skipped}개 -> {dst}")
