import React, { useEffect, useRef, useState } from "react";
import { bindValue, trigger, useValue } from "cs2/api";
import { Icon, Portal, Scrollable } from "cs2/ui";
import mailboxIcon from "../assets/mailbox.svg";
import { useTranslation } from "./useTranslation";
import styles from "./MailPanel.module.scss";

const districtsListBinding = bindValue<string>("autoMailBoxes", "districtsList", "[]");
const selectedDistrictBinding = bindValue<number>("autoMailBoxes", "selectedDistrict", 0);
const autoPlaceBinding = bindValue<boolean>("autoMailBoxes", "autoPlaceEnabled", true);
const autoIntervalBinding = bindValue<number>("autoMailBoxes", "autoIntervalMinutes", 30);
const nextCheckSecondsBinding = bindValue<number>("autoMailBoxes", "nextCheckSeconds", 1800);
const isSimPausedBinding = bindValue<boolean>("autoMailBoxes", "isSimPaused", false);
const onlyOccupiedBinding = bindValue<boolean>("autoMailBoxes", "onlyRoadsWithBuildings", false);
const showOverlayBinding = bindValue<boolean>("autoMailBoxes", "showOverlay", true);
const thresholdBinding = bindValue<number>("autoMailBoxes", "coverageThreshold", 50);
const radiusBinding = bindValue<number>("autoMailBoxes", "coverageRadius", 500);
const minSpacingBinding = bindValue<number>("autoMailBoxes", "minSpacing", 300);
const selectedModelBinding = bindValue<string>("autoMailBoxes", "selectedModel", "");
const modelOptionsBinding = bindValue<string>("autoMailBoxes", "modelOptions", "[]");
const reportJsonBinding = bindValue<string>("autoMailBoxes", "reportJson", "{}");

interface DistrictOption {
    id: number;
    name: string;
}

interface ModelOption {
    name: string;
    title: string;
    icon: string;
    range: number;
    mailCapacity: number;
}

interface MailReport {
    eligibleCount?: number;
    coveredCount?: number;
    uncoveredCount?: number;
    existingMailboxCount?: number;
    plannedCount?: number;
    coveragePercent?: number;
    districtName?: string;
    statusText?: string;
    modVersion?: string;
}

interface MailPanelProps {
    onClose: () => void;
}

interface RangeControlProps {
    label: string;
    valueText: string;
    value: number;
    min: number;
    max: number;
    step: number;
    onChange: (next: number) => void;
}

const formatInterval = (minutes: number): string => {
    if (minutes < 60) return `${minutes} min`;
    const hrs = Math.floor(minutes / 60);
    const rem = minutes % 60;
    return rem === 0 ? `${hrs} hr` : `${hrs} hr ${rem} min`;
};

const formatCountdown = (seconds: number): string => {
    const safe = Math.max(0, Math.floor(seconds));
    const hrs = Math.floor(safe / 3600);
    const mins = Math.floor((safe % 3600) / 60);
    const secs = safe % 60;
    const pad = (n: number) => (n < 10 ? `0${n}` : `${n}`);
    return hrs > 0 ? `${hrs}:${pad(mins)}:${pad(secs)}` : `${pad(mins)}:${pad(secs)}`;
};

const RangeControl: React.FC<RangeControlProps> = ({
    label,
    valueText,
    value,
    min,
    max,
    step,
    onChange,
}) => {
    const pct = Math.max(0, Math.min(100, ((value - min) / (max - min)) * 100));
    const barRef = useRef<HTMLDivElement | null>(null);
    const draggingSliderRef = useRef(false);

    const updateFromClientX = (clientX: number) => {
        const el = barRef.current;
        if (!el) return;
        const rect = el.getBoundingClientRect();
        if (rect.width <= 0) return;
        const ratio = Math.max(0, Math.min(1, (clientX - rect.left) / rect.width));
        const raw = min + ratio * (max - min);
        const snapped = Math.round(raw / step) * step;
        onChange(Math.max(min, Math.min(max, snapped)));
    };

    useEffect(() => {
        const onMouseMove = (ev: MouseEvent) => {
            if (!draggingSliderRef.current) return;
            updateFromClientX(ev.clientX);
        };
        const onMouseUp = () => {
            draggingSliderRef.current = false;
        };
        window.addEventListener("mousemove", onMouseMove);
        window.addEventListener("mouseup", onMouseUp);
        return () => {
            window.removeEventListener("mousemove", onMouseMove);
            window.removeEventListener("mouseup", onMouseUp);
        };
    });

    const handleMouseDown = (e: React.MouseEvent<HTMLDivElement>) => {
        e.preventDefault();
        draggingSliderRef.current = true;
        updateFromClientX(e.clientX);
    };

    return (
        <div className={styles.sliderBlock}>
            <div className={styles.sliderHeader}>
                <span className={styles.labelStrong}>{label}</span>
                <span className={styles.sliderValue}>{valueText}</span>
            </div>
            <div className={styles.sliderTrackRow}>
                <button
                    type="button"
                    className={styles.stepBtn}
                    onClick={() => onChange(Math.max(min, value - step))}
                >
                    -
                </button>
                <div ref={barRef} className={styles.barContainer} onMouseDown={handleMouseDown}>
                    <div className={styles.barFill} style={{ width: `${pct}%` }} />
                    <div className={styles.barThumb} style={{ left: `${pct}%` }} />
                </div>
                <button
                    type="button"
                    className={styles.stepBtn}
                    onClick={() => onChange(Math.min(max, value + step))}
                >
                    +
                </button>
            </div>
        </div>
    );
};

interface DropdownOption {
    key: string;
    label: string;
    icon?: string;
}

interface DropdownSelectProps {
    isOpen: boolean;
    activeLabel: string;
    activeKey: string;
    options: DropdownOption[];
    onToggle: (openNext: boolean) => void;
    onSelect: (key: string) => void;
    onBeforeOpen?: () => void;
}

const DropdownSelect: React.FC<DropdownSelectProps> = ({
    isOpen,
    activeLabel,
    activeKey,
    options,
    onToggle,
    onSelect,
    onBeforeOpen,
}) => {
    const triggerRef = useRef<HTMLButtonElement>(null);
    const [menuPos, setMenuPos] = useState<{
        left: number;
        width: number;
        maxHeight: number;
        top?: number;
        bottom?: number;
    } | null>(null);

    const handleToggle = (e: React.MouseEvent) => {
        e.stopPropagation();
        if (isOpen) {
            onToggle(false);
            return;
        }

        if (onBeforeOpen) onBeforeOpen();

        const rect = triggerRef.current?.getBoundingClientRect();
        if (rect) {
            const spaceBelow = window.innerHeight - rect.bottom - 12;
            const spaceAbove = rect.top - 12;
            const openDown = spaceBelow >= 140 || spaceBelow >= spaceAbove;
            const maxHeight = Math.min(220, Math.max(96, openDown ? spaceBelow : spaceAbove));

            setMenuPos({
                left: rect.left,
                width: Math.max(rect.width, 180),
                maxHeight,
                ...(openDown
                    ? { top: rect.bottom + 4 }
                    : { bottom: window.innerHeight - rect.top + 4 }),
            });
        }
        onToggle(true);
    };

    return (
        <div className={styles.selectBox}>
            <button
                ref={triggerRef}
                type="button"
                className={styles.selectTrigger}
                onClick={handleToggle}
            >
                <span className={styles.selectTriggerLabel}>{activeLabel}</span>
                <Icon
                    src="Media/Glyphs/FilledArrowRight.svg"
                    className={`${styles.selectArrow} ${isOpen ? styles.selectArrowOpen : ""}`}
                    tinted={true}
                />
            </button>
            {isOpen && (
                <Portal>
                    <div
                        className={styles.dropdownBackdrop}
                        onClick={(e) => {
                            e.stopPropagation();
                            onToggle(false);
                        }}
                    />
                    <div
                        className={styles.selectMenu}
                        style={
                            menuPos
                                ? {
                                      left: `${menuPos.left}px`,
                                      width: `${menuPos.width}px`,
                                      maxHeight: `${menuPos.maxHeight}px`,
                                      ...(menuPos.top !== undefined
                                          ? { top: `${menuPos.top}px` }
                                          : { bottom: `${menuPos.bottom}px` }),
                                  }
                                : undefined
                        }
                        onClick={(e) => e.stopPropagation()}
                    >
                        <Scrollable
                            vertical
                            trackVisibility="scrollable"
                            className={styles.selectScrollable}
                            style={menuPos ? { maxHeight: `${Math.max(80, menuPos.maxHeight - 8)}px` } : undefined}
                        >
                            <div className={styles.selectList}>
                                {options.map((opt) => {
                                    const active = opt.key === activeKey;
                                    return (
                                        <button
                                            key={opt.key}
                                            type="button"
                                            className={`${styles.selectItem} ${active ? styles.selectItemActive : ""}`}
                                            onClick={(e) => {
                                                e.stopPropagation();
                                                onToggle(false);
                                                onSelect(opt.key);
                                            }}
                                        >
                                            <span className={styles.selectItemLeft}>
                                                {opt.icon && <img src={opt.icon} className={styles.modelIcon} alt="" />}
                                                <span className={styles.selectItemLabel}>{opt.label}</span>
                                            </span>
                                            {active && (
                                                <Icon
                                                    src="Media/Glyphs/Checkmark.svg"
                                                    className={styles.selectCheckIcon}
                                                    tinted={true}
                                                />
                                            )}
                                        </button>
                                    );
                                })}
                            </div>
                        </Scrollable>
                    </div>
                </Portal>
            )}
        </div>
    );
};

export const MailPanel: React.FC<MailPanelProps> = ({ onClose }) => {
    const t = useTranslation();

    const districtsRaw = useValue(districtsListBinding);
    const selectedDistrict = useValue(selectedDistrictBinding);
    const autoPlace = useValue(autoPlaceBinding);
    const autoInterval = useValue(autoIntervalBinding);
    const nextCheckSeconds = useValue(nextCheckSecondsBinding);
    const isSimPaused = useValue(isSimPausedBinding);
    const onlyOccupied = useValue(onlyOccupiedBinding);
    const showOverlay = useValue(showOverlayBinding);
    const threshold = useValue(thresholdBinding);
    const radius = useValue(radiusBinding);
    const minSpacing = useValue(minSpacingBinding);
    const selectedModel = useValue(selectedModelBinding);
    const modelsRaw = useValue(modelOptionsBinding);
    const reportRaw = useValue(reportJsonBinding);

    const [districtDropdownOpen, setDistrictDropdownOpen] = useState(false);
    const [modelDropdownOpen, setModelDropdownOpen] = useState(false);
    const [confirmClear, setConfirmClear] = useState(false);

    const [pos, setPos] = useState({ x: 40, y: 92 });
    const draggingRef = useRef(false);
    const dragOffsetRef = useRef({ x: 0, y: 0 });

    useEffect(() => {
        const onMove = (ev: MouseEvent) => {
            if (!draggingRef.current) return;
            setPos({
                x: Math.max(8, ev.clientX - dragOffsetRef.current.x),
                y: Math.max(8, ev.clientY - dragOffsetRef.current.y),
            });
        };
        const onUp = () => {
            draggingRef.current = false;
        };
        window.addEventListener("mousemove", onMove);
        window.addEventListener("mouseup", onUp);
        return () => {
            window.removeEventListener("mousemove", onMove);
            window.removeEventListener("mouseup", onUp);
        };
    }, []);

    let districts: DistrictOption[] = [];
    try {
        const parsed = JSON.parse(districtsRaw || "[]");
        if (Array.isArray(parsed)) districts = parsed;
    } catch {
        districts = [];
    }

    let models: ModelOption[] = [];
    try {
        const parsed = JSON.parse(modelsRaw || "[]");
        if (Array.isArray(parsed)) models = parsed;
    } catch {
        models = [];
    }

    let report: MailReport = {};
    try {
        report = JSON.parse(reportRaw || "{}");
    } catch {
        report = {};
    }

    const activeDistrictName =
        districts.find((d) => d.id === selectedDistrict)?.name || t("AllCity", "All City");
    const activeModelTitle =
        models.find((m) => m.name === selectedModel)?.title || t("ModelAuto", "Auto (Default)");

    const coveragePct = report.coveragePercent ?? 100;
    const uncoveredCount = report.uncoveredCount ?? 0;
    const existingCount = report.existingMailboxCount ?? 0;
    const plannedCount = report.plannedCount ?? 0;
    const modVersion = report.modVersion || "1.0.0";

    const handleClearClick = () => {
        if (!confirmClear) {
            setConfirmClear(true);
            return;
        }
        setConfirmClear(false);
        trigger("autoMailBoxes", "clearScope");
    };

    const startDrag = (ev: React.MouseEvent<HTMLDivElement>) => {
        if ((ev.target as HTMLElement).closest("button")) return;
        draggingRef.current = true;
        dragOffsetRef.current = { x: ev.clientX - pos.x, y: ev.clientY - pos.y };
    };

    return (
        <div className={styles.panel} style={{ left: `${pos.x}px`, top: `${pos.y}px` }}>
            <div className={styles.header} onMouseDown={startDrag}>
                <div className={styles.headerLeft}>
                    <img src={mailboxIcon} className={styles.headerIcon} alt="" />
                    <span className={styles.headerTitle}>{t("Title", "Auto Mail Boxes")}</span>
                    <span className={styles.versionTag}>v{modVersion}</span>
                </div>
                <button type="button" className={styles.closeBtn} onClick={onClose}>
                    ×
                </button>
            </div>

            <div className={styles.body}>
                {/* Coverage Stats Summary */}
                <div className={styles.statsRow}>
                    <div className={styles.statCard}>
                        <span className={`${styles.statValue} ${coveragePct >= 95 ? styles.statGood : styles.statWarn}`}>
                            {coveragePct}%
                        </span>
                        <span className={styles.statLabel}>{t("CoverageRate", "Coverage")}</span>
                    </div>
                    <div className={styles.statCard}>
                        <span className={`${styles.statValue} ${uncoveredCount === 0 ? styles.statGood : styles.statWarn}`}>
                            {uncoveredCount}
                        </span>
                        <span className={styles.statLabel}>{t("UncoveredRoads", "Uncovered")}</span>
                    </div>
                    <div className={styles.statCard}>
                        <span className={`${styles.statValue} ${styles.statInfo}`}>{existingCount}</span>
                        <span className={styles.statLabel}>{t("ActiveMailboxes", "Mailboxes")}</span>
                    </div>
                    <div className={styles.statCard}>
                        <span className={styles.statValue}>{plannedCount}</span>
                        <span className={styles.statLabel}>{t("PlannedSpots", "Planned Spots")}</span>
                    </div>
                </div>

                {/* Scope & Automation Controls */}
                <div className={styles.section}>
                    <div className={styles.rowBetween}>
                        <div className={styles.toggleLabelBlock}>
                            <span className={styles.labelStrong}>{t("AutoMode", "Auto-Place Mode")}</span>
                            <span className={styles.labelHint}>
                                {t("AutoModeDesc", "Automatically check uncovered areas and place mailboxes on schedule")}
                            </span>
                        </div>
                        <button
                            type="button"
                            className={`${styles.toggleBtn} ${autoPlace ? styles.toggleBtnOn : ""}`}
                            onClick={() => trigger("autoMailBoxes", "setAutoPlaceEnabled", !autoPlace)}
                        >
                            {autoPlace ? "ON" : "OFF"}
                        </button>
                    </div>

                    <RangeControl
                        label={t("AutoInterval", "Check Interval")}
                        valueText={formatInterval(autoInterval)}
                        value={autoInterval}
                        min={5}
                        max={120}
                        step={5}
                        onChange={(v) => trigger("autoMailBoxes", "setAutoIntervalMinutes", v)}
                    />

                    <div className={styles.timerBadge}>
                        {!autoPlace
                            ? t("NextCheckOff", "Auto-check is turned off")
                            : isSimPaused
                            ? t("NextCheckPaused", "Timer paused ({0} remaining)", formatCountdown(nextCheckSeconds))
                            : t("NextCheckIn", "Next auto check in: {0}", formatCountdown(nextCheckSeconds))}
                    </div>

                    <div className={styles.rowBetween}>
                        <span className={styles.labelStrong}>{t("OnlyOccupied", "Only Roads With Buildings")}</span>
                        <button
                            type="button"
                            className={`${styles.toggleBtn} ${onlyOccupied ? styles.toggleBtnOn : ""}`}
                            onClick={() => trigger("autoMailBoxes", "setOnlyRoadsWithBuildings", !onlyOccupied)}
                        >
                            {onlyOccupied ? "ON" : "OFF"}
                        </button>
                    </div>

                    <div className={styles.rowBetween}>
                        <span className={styles.labelStrong}>{t("ShowOverlay", "3D Preview Markers")}</span>
                        <button
                            type="button"
                            className={`${styles.toggleBtn} ${showOverlay ? styles.toggleBtnOn : ""}`}
                            onClick={() => trigger("autoMailBoxes", "setShowOverlay", !showOverlay)}
                        >
                            {showOverlay ? "ON" : "OFF"}
                        </button>
                    </div>
                </div>

                {/* Scope & Model Selection */}
                <div className={styles.section}>
                    <div className={styles.fieldRow}>
                        <span className={styles.fieldLabel}>{t("Scope", "Scope")}</span>
                        <DropdownSelect
                            isOpen={districtDropdownOpen}
                            activeLabel={activeDistrictName}
                            activeKey={String(selectedDistrict)}
                            options={districts.map((d) => ({ key: String(d.id), label: d.name }))}
                            onBeforeOpen={() => trigger("autoMailBoxes", "refreshDistricts")}
                            onToggle={(open) => {
                                setDistrictDropdownOpen(open);
                                if (open) setModelDropdownOpen(false);
                            }}
                            onSelect={(key) => {
                                setConfirmClear(false);
                                trigger("autoMailBoxes", "setSelectedDistrict", Number(key));
                            }}
                        />
                    </div>

                    <div className={styles.fieldRow}>
                        <span className={styles.fieldLabel}>{t("MailboxModel", "Mailbox Model")}</span>
                        <DropdownSelect
                            isOpen={modelDropdownOpen}
                            activeLabel={activeModelTitle}
                            activeKey={selectedModel || ""}
                            options={[
                                { key: "", label: t("ModelAuto", "Auto (Default)") },
                                ...models.map((m) => ({
                                    key: m.name,
                                    label: m.title,
                                    icon: m.icon,
                                })),
                            ]}
                            onToggle={(open) => {
                                setModelDropdownOpen(open);
                                if (open) setDistrictDropdownOpen(false);
                            }}
                            onSelect={(key) => {
                                trigger("autoMailBoxes", "setSelectedModel", key);
                            }}
                        />
                    </div>
                </div>

                {/* Coverage & Spacing Sliders */}
                <div className={styles.section}>
                    <RangeControl
                        label={t("Threshold", "Uncovered Threshold")}
                        valueText={`${threshold}%`}
                        value={threshold}
                        min={0}
                        max={100}
                        step={5}
                        onChange={(v) => trigger("autoMailBoxes", "setCoverageThreshold", v)}
                    />
                    <RangeControl
                        label={t("CoverageRadius", "Coverage Radius")}
                        valueText={`${radius} m`}
                        value={radius}
                        min={100}
                        max={900}
                        step={10}
                        onChange={(v) => trigger("autoMailBoxes", "setCoverageRadius", v)}
                    />
                    <RangeControl
                        label={t("MinSpacing", "Min Spacing")}
                        valueText={`${minSpacing} m`}
                        value={minSpacing}
                        min={100}
                        max={500}
                        step={10}
                        onChange={(v) => trigger("autoMailBoxes", "setMinSpacing", v)}
                    />
                </div>

                {/* Live Status */}
                <div className={styles.statusBox}>
                    {report.statusText ||
                        (plannedCount > 0
                            ? t("PreviewSummary", "{0} spot(s) queued to cover {1} uncovered street segment(s)", plannedCount, uncoveredCount)
                            : t("EmptyUncovered", "All eligible roads already have mail coverage."))}
                </div>

                {/* Action Buttons */}
                <div className={styles.actionsPrimary}>
                    <button
                        type="button"
                        className={styles.btn}
                        onClick={() => {
                            setConfirmClear(false);
                            trigger("autoMailBoxes", "scanPreview");
                        }}
                    >
                        {t("ScanPreview", "Rescan")}
                    </button>
                    <button
                        type="button"
                        className={`${styles.btn} ${styles.btnPrimary}`}
                        onClick={() => {
                            setConfirmClear(false);
                            trigger("autoMailBoxes", "placeNow");
                        }}
                    >
                        {t("PlaceNow", "Place Now")}{plannedCount > 0 ? ` (${plannedCount})` : ""}
                    </button>
                </div>

                <div className={styles.actionsSecondary}>
                    <button
                        type="button"
                        className={styles.btn}
                        onClick={() => {
                            setConfirmClear(false);
                            trigger("autoMailBoxes", "pruneRedundant");
                        }}
                    >
                        {t("RemoveRedundant", "Prune Close")}
                    </button>
                    <button
                        type="button"
                        className={`${styles.btn} ${styles.btnDanger}`}
                        onClick={handleClearClick}
                    >
                        {confirmClear ? t("ConfirmClear", "Click Again to Confirm") : t("ClearAll", "Clear Scope")}
                    </button>
                </div>
            </div>
        </div>
    );
};
