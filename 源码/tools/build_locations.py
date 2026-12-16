# -*- coding: utf-8 -*-
"""
由「中国天气城市编码表 (qwd/LocationList)」+「modood 行政区划全称」生成程序内置的
locations.json：省 -> 市 -> 区县，含小米天气 locationKey 编码、经纬度、行政区划代码。

用法: python build_locations.py <China-City-List-latest.csv> <pcas-code.json> <out.json>
"""
import csv
import json
import sys
from collections import OrderedDict

OVERRIDES = {
    "大柴旦": "大柴旦行政区",
    "西沙": "西沙区",
    "南沙": "南沙区",
    "两江新区": "两江新区",
}


def main(csv_path, modood_path, out_path):
    modood = json.load(open(modood_path, encoding="utf-8"))
    area_names = {}
    for prov in modood:
        for city in prov.get("children", []):
            for area in city.get("children", []):
                area_names[area["code"]] = area["name"]

    rows = list(csv.reader(open(csv_path, encoding="utf-8-sig")))
    header_idx = next(i for i, r in enumerate(rows) if r and r[0] == "Location_ID")
    data = [r for r in rows[header_idx + 1:] if len(r) >= 14 and r[0].startswith("101") and len(r[0]) == 9]

    provinces = OrderedDict()
    seen_ids = set()
    for r in data:
        loc_id = r[0].strip()
        short = r[2].strip()
        prov_name = r[7].strip()
        city_name = r[9].strip()
        lat = round(float(r[11]), 4)
        lon = round(float(r[12]), 4)
        ad = r[13].strip()
        if loc_id in seen_ids:
            continue
        seen_ids.add(loc_id)

        if ad in area_names:
            district_name = area_names[ad]
        elif ad == "-" or ad.endswith("00"):
            # 城市级编码（市辖区汇总 / 直辖市全市）
            district_name = ("%s（全市）" % city_name) if city_name == prov_name else ("%s（市辖区）" % city_name)
        else:
            if short in OVERRIDES:
                district_name = OVERRIDES[short]
            elif short.endswith(("区", "县", "市", "旗")):
                district_name = short
            else:
                district_name = short + "区"

        prov = provinces.setdefault(prov_name, OrderedDict())
        city = prov.setdefault(city_name, [])
        city.append(OrderedDict([
            ("id", loc_id),
            ("name", district_name),
            ("short", short),
            ("lat", lat),
            ("lon", lon),
            ("ad", ad),
        ]))

    result = OrderedDict([("version", "China-City-List v202506200"), ("provinces", [])])
    total = 0
    for prov_name, cities in provinces.items():
        p = OrderedDict([("name", prov_name), ("cities", [])])
        for city_name, districts in cities.items():
            p["cities"].append(OrderedDict([("name", city_name), ("districts", districts)]))
            total += len(districts)
        result["provinces"].append(p)

    json.dump(result, open(out_path, "w", encoding="utf-8"), ensure_ascii=False, separators=(",", ":"))
    print("provinces=%d cities=%d districts=%d" % (
        len(result["provinces"]),
        sum(len(p["cities"]) for p in result["provinces"]),
        total,
    ))
    # 校验默认辖区
    for p in result["provinces"]:
        for c in p["cities"]:
            for d in c["districts"]:
                if d["id"] == "101200605":
                    print("DEFAULT:", p["name"], c["name"], d["name"], d)
                    assert p["name"] == "湖北省" and c["name"] == "黄石市" and d["name"] == "下陆区"


if __name__ == "__main__":
    main(sys.argv[1], sys.argv[2], sys.argv[3])