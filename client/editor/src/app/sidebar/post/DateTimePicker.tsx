/**
 * 日期时间选择（照 WordPress components 的 DateTimePicker）：上面「时间」——时 : 分两个框加（12 小时制时）
 * 上午 / 下午两格；中间「日期」——年、月、日；下面一个月历：← 月份 年 →、一行星期、日期格子，
 * 选中的那天是主题色圆点。所有数值都按站点时区算（站点时区在页面数据里）。
 */
import { __, sprintf } from "@netpress/editor-sdk";
import { useState } from "preact/hooks";
import { Button } from "../../components/Button";
import { SelectControl, ToggleGroupControl, VisuallyHidden } from "../controls/controls";
import {
  monthLabels,
  weekdayLabels,
  daysInMonth,
  monthGrid,
  weekOrder,
  type ZonedParts,
} from "./format";

export interface DateTimePickerProps {
  /** 当前选中的年月日时分（站点时区）。 */
  readonly value: ZonedParts;
  readonly onChange: (value: ZonedParts) => void;
  /** 一周从周几开始（0 = 周日）。 */
  readonly weekStart: number;
  /** 12 小时制（站点的时间格式带 h / tt）。 */
  readonly twelveHour: boolean;
}

const pad = (value: number) => String(value).padStart(2, "0");

/** 夹在 1 到这个月的天数之间。 */
function clampDay(year: number, month: number, day: number): number {
  return Math.min(Math.max(1, day), daysInMonth(year, month));
}

/** 日期时间选择。 */
export function DateTimePicker({ value, onChange, weekStart, twelveHour }: DateTimePickerProps) {
  // 月历翻页用自己的「正在看哪个月」，不动选中的日期
  const [view, setView] = useState({ year: value.year, month: value.month });
  const change = (patch: Partial<ZonedParts>) => {
    const next = { ...value, ...patch };
    onChange({ ...next, day: clampDay(next.year, next.month, next.day) });
  };
  const shift = (delta: number) => {
    const raw = view.month - 1 + delta;
    setView({ year: view.year + Math.floor(raw / 12), month: (((raw % 12) + 12) % 12) + 1 });
  };
  const hours12 = value.hours % 12 === 0 ? 12 : value.hours % 12;
  const meridiem = value.hours < 12 ? "am" : "pm";
  const setHours = (raw: number) => {
    if (!twelveHour) {
      change({ hours: Math.min(23, Math.max(0, raw)) });
      return;
    }
    const base = Math.min(12, Math.max(1, raw)) % 12;
    change({ hours: meridiem === "pm" ? base + 12 : base });
  };
  const { blanks, days } = monthGrid(view.year, view.month, weekStart);
  const cells: (number | null)[] = [
    ...Array.from({ length: blanks }, () => null),
    ...Array.from({ length: days }, (_, index) => index + 1),
  ];
  const months = monthLabels().map((label, index) => ({ value: String(index + 1), label }));

  return (
    <div class="npe-sb-datetime">
      <div class="npe-sb-datetime__group">
        <span class="npe-sb-label" id="npe-sb-datetime-time">
          {__("DateTimePicker.Time")}
        </span>
        <div class="npe-sb-datetime__row" aria-labelledby="npe-sb-datetime-time">
          <span class="npe-sb-datetime__time">
            <VisuallyHidden as="label" id="npe-sb-datetime-hours">
              {__("DateTimePicker.Hour")}
            </VisuallyHidden>
            <input
              class="npe-sb-input npe-sb-datetime__number"
              type="number"
              aria-labelledby="npe-sb-datetime-hours"
              min={twelveHour ? 1 : 0}
              max={twelveHour ? 12 : 23}
              value={twelveHour ? String(hours12) : pad(value.hours)}
              onChange={(event) => setHours(Number(event.currentTarget.value))}
            />
            <span class="npe-sb-datetime__colon" aria-hidden="true">
              :
            </span>
            <VisuallyHidden as="label" id="npe-sb-datetime-minutes">
              {__("DateTimePicker.Minute")}
            </VisuallyHidden>
            <input
              class="npe-sb-input npe-sb-datetime__number"
              type="number"
              aria-labelledby="npe-sb-datetime-minutes"
              min={0}
              max={59}
              value={pad(value.minutes)}
              onChange={(event) =>
                change({ minutes: Math.min(59, Math.max(0, Number(event.currentTarget.value))) })
              }
            />
          </span>
          {twelveHour && (
            <ToggleGroupControl
              class="npe-sb-datetime__meridiem"
              label={__("DateTimePicker.AMOrPM")}
              value={meridiem}
              options={[
                { value: "am", label: __("DateTimePicker.Am") },
                { value: "pm", label: __("DateTimePicker.Pm") },
              ]}
              onChange={(next) =>
                change({ hours: next === "pm" ? (value.hours % 12) + 12 : value.hours % 12 })
              }
            />
          )}
        </div>
      </div>
      <div class="npe-sb-datetime__group">
        <span class="npe-sb-label" id="npe-sb-datetime-date">
          {__("DateTimePicker.Date")}
        </span>
        <div class="npe-sb-datetime__row" aria-labelledby="npe-sb-datetime-date">
          <VisuallyHidden as="label" id="npe-sb-datetime-year">
            {__("DateTimePicker.Year")}
          </VisuallyHidden>
          <input
            class="npe-sb-input npe-sb-datetime__year"
            type="number"
            aria-labelledby="npe-sb-datetime-year"
            min={1}
            max={9999}
            value={String(value.year)}
            onChange={(event) => change({ year: Number(event.currentTarget.value) })}
          />
          <SelectControl
            class="npe-sb-datetime__month"
            label={__("DateTimePicker.Month")}
            hideLabel
            value={String(value.month)}
            options={months}
            onChange={(next) => {
              const month = Number(next);
              setView({ year: value.year, month });
              change({ month });
            }}
          />
          <VisuallyHidden as="label" id="npe-sb-datetime-day">
            {__("DateTimePicker.Day")}
          </VisuallyHidden>
          <input
            class="npe-sb-input npe-sb-datetime__day"
            type="number"
            aria-labelledby="npe-sb-datetime-day"
            min={1}
            max={31}
            value={String(value.day)}
            onChange={(event) => change({ day: Number(event.currentTarget.value) })}
          />
        </div>
      </div>
      <div class="npe-sb-calendar">
        <div class="npe-sb-calendar__head">
          <Button
            size="compact"
            icon="arrow-left"
            label={__("DateTimePicker.PreviousMonth")}
            onClick={() => shift(-1)}
          />
          <strong class="npe-sb-calendar__month" aria-live="polite">
            {sprintf(__("DateTimePicker.DateTime"), months[view.month - 1]?.label, view.year)}
          </strong>
          <Button
            size="compact"
            icon="arrow-right"
            label={__("DateTimePicker.NextMonth")}
            onClick={() => shift(1)}
          />
        </div>
        <div class="npe-sb-calendar__grid" role="grid" aria-label={__("DateTimePicker.Date")}>
          <div class="npe-sb-calendar__week" role="row">
            {weekOrder(weekStart).map((day) => (
              <span class="npe-sb-calendar__weekday" role="columnheader" key={day}>
                {weekdayLabels()[day]}
              </span>
            ))}
          </div>
          <div class="npe-sb-calendar__days" role="row">
            {cells.map((day, index) =>
              day === null ? (
                <span class="npe-sb-calendar__blank" key={`blank-${index}`} />
              ) : (
                <button
                  type="button"
                  key={day}
                  role="gridcell"
                  class={`npe-sb-calendar__day ${
                    day === value.day && view.year === value.year && view.month === value.month
                      ? "is-selected"
                      : ""
                  }`}
                  aria-pressed={
                    day === value.day && view.year === value.year && view.month === value.month
                  }
                  aria-label={sprintf(
                    __("DateTimePicker.YearMonthDay"),
                    view.year,
                    view.month,
                    day,
                  )}
                  onClick={() => change({ year: view.year, month: view.month, day })}
                >
                  {day}
                </button>
              ),
            )}
          </div>
        </div>
      </div>
    </div>
  );
}
