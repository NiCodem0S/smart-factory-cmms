import { ReactNode, useContext } from "react";
import { Menu, Building2, Moon, Sun } from "lucide-react";
import { useFactory } from "../../context/FactoryContext";
import Select from "../common/Select";
import { useAuth } from "../../context/AuthContext";
import { NavigationContext } from "../../context/NavigationContext";
import { useTheme } from "../../context/ThemeContext";

interface HeaderProps {
    leftContent?: ReactNode;
    rightContent?: ReactNode;
    children?: ReactNode;
    showHallSelector?: boolean;
}

export default function Header({ leftContent, rightContent, children, showHallSelector = true }: HeaderProps) {
    const { selectedHallId, setSelectedHallId, halls, isLoadingHalls } = useFactory();
    const { user } = useAuth();
    const { theme, toggleTheme } = useTheme();
    const navigation = useContext(NavigationContext);
    const isSuperAdmin = user?.role === "SuperAdmin";

    const hallOptions = isSuperAdmin
        ? [
            { value: null, label: "All Factory Halls (Global)" },
            ...halls.map((hall) => ({
                value: hall.id,
                label: hall.name,
            })),
        ]
        : halls.map((hall) => ({
            value: hall.id,
            label: hall.name,
        }));

    return (
        <header
            className="h-16 shadow-sm border-b flex items-center justify-between gap-2 px-4 md:px-8 shrink-0 z-100 transition-colors"
            style={{
                background: "var(--sf-surface)",
                borderColor: "var(--sf-border)",
                color: "var(--sf-text)",
            }}
        >
            <div className="flex min-w-0 items-center gap-2 sm:gap-3">
                {navigation && (
                    <button
                        type="button"
                        onClick={navigation.toggle}
                        className="md:hidden shrink-0 p-1.5 rounded-lg border cursor-pointer"
                        style={{
                            borderColor: "var(--sf-border)",
                            color: "var(--sf-muted)",
                        }}
                        aria-label="Toggle navigation"
                        aria-controls="app-sidebar"
                        aria-expanded={navigation.isOpen}
                    >
                        <Menu className="w-5 h-5" />
                    </button>
                )}
                {leftContent || children}
            </div>

            {/* Right side of the header */}
            <div className="flex items-center gap-2.5 sm:gap-3">
                {/* Factory hall selector */}
                {showHallSelector && (
                    <Select
                        value={selectedHallId}
                        onChange={(val) => setSelectedHallId(val)}
                        options={hallOptions}
                        icon={<Building2 className="w-4 h-4" style={{ color: "var(--sf-muted)" }} />}
                        disabled={isLoadingHalls || !isSuperAdmin}
                        headerTitle="Select Factory Hall"
                        buttonClassName="max-sm:max-w-[47vw] max-sm:px-2"
                    />
                )}

                {/* Optional content supplied by the current view */}
                {rightContent}

                {/* Unified theme toggle */}
                <button
                    type="button"
                    onClick={toggleTheme}
                    className="inline-flex items-center justify-center p-2 rounded-xl border transition-colors cursor-pointer shrink-0"
                    style={{
                        background: theme === "dark" ? "var(--sf-accent-soft)" : "var(--sf-surface-2)",
                        borderColor: theme === "dark" ? "var(--sf-accent)" : "var(--sf-border)",
                        color: theme === "dark" ? "var(--sf-accent)" : "var(--sf-text-2)",
                    }}
                    title={theme === "dark" ? "Switch to light mode" : "Switch to dark mode"}
                    aria-label="Toggle dark mode"
                >
                    {theme === "dark" ? <Sun className="w-4 h-4" /> : <Moon className="w-4 h-4" />}
                </button>
            </div>
        </header>
    );
}
