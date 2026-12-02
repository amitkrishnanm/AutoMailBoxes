import React from "react";
import { bindValue, trigger, useValue } from "cs2/api";
import { Button, Portal, Tooltip } from "cs2/ui";
import mailboxIcon from "../assets/mailbox.svg";
import { MailPanel } from "./MailPanel";
import { useTranslation } from "./useTranslation";
import styles from "./AutoMailBoxesMenu.module.scss";

const panelVisibleBinding = bindValue<boolean>("autoMailBoxes", "panelVisible", false);
const reportJsonBinding = bindValue<string>("autoMailBoxes", "reportJson", "{}");

interface MailReportSummary {
    plannedCount?: number;
    uncoveredCount?: number;
}

export const AutoMailBoxesMenuButton: React.FC = () => {
    const t = useTranslation();
    const panelVisible = useValue(panelVisibleBinding);
    const reportJson = useValue(reportJsonBinding);

    let plannedCount = 0;
    try {
        const parsed = JSON.parse(reportJson || "{}") as MailReportSummary;
        plannedCount = parsed.plannedCount ?? 0;
    } catch {
        // Ignore malformed report payload
    }

    return (
        <div className={styles.container}>
            <Tooltip tooltip={t("ToolbarTooltip", "Auto Mail Boxes — Coverage & Placement")}>
                <Button
                    variant="floating"
                    src={mailboxIcon}
                    selected={panelVisible}
                    onSelect={() => trigger("autoMailBoxes", "togglePanel")}
                    className={styles.toolbarButton}
                >
                    {plannedCount > 0 && (
                        <span className={`${styles.badge} ${styles.badgeWarn}`}>
                            {plannedCount > 99 ? "99+" : plannedCount}
                        </span>
                    )}
                </Button>
            </Tooltip>
        </div>
    );
};

export const AutoMailBoxesPanel: React.FC = () => {
    const panelVisible = useValue(panelVisibleBinding);
    if (!panelVisible) return null;

    return (
        <Portal>
            <MailPanel onClose={() => trigger("autoMailBoxes", "closePanel")} />
        </Portal>
    );
};
