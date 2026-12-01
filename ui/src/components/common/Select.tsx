import { useState, useRef, useEffect, ReactNode } from "react";
import { ChevronDown, Check } from "lucide-react";

export interface SelectOption<T = string | null> {
    value: T;
    label: string;
    icon?: ReactNode;
    description?: string;
}

export interface SelectProps<T = string | null> {
    value: T;
    onChange: (value: T) => void;
    options: readonly SelectOption<T>[] | SelectOption<T>[];
    placeholder?: string;
    icon?: ReactNode;
    disabled?: boolean;
    headerTitle?: string;
    className?: string;
    buttonClassName?: string;
    menuClassName?: string;
    align?: "left" | "right";
    maxMenuHeight?: string;
}

export default function Select<T = string | null>({
    value,
    onChange,
    options,
    placeholder = "Select...",
    icon,
    disabled = false,
    headerTitle,
    className = "",
    buttonClassName = "",
    menuClassName = "",
    align = "right",
    maxMenuHeight = "max-h-60",
}: SelectProps<T>) {
    const [isOpen, setIsOpen] = useState(false);
    const dropdownRef = useRef<HTMLDivElement>(null);

    useEffect(() => {
        function handleClickOutside(event: MouseEvent) {
            if (dropdownRef.current && !dropdownRef.current.contains(event.target as Node)) {
                setIsOpen(false);
            }
        }

        function handleKeyDown(event: KeyboardEvent) {
            if (event.key === "Escape") {
                setIsOpen(false);
            }
        }

        if (isOpen) {
            document.addEventListener("mousedown", handleClickOutside);
            document.addEventListener("keydown", handleKeyDown);
        }

        return () => {
            document.removeEventListener("mousedown", handleClickOutside);
            document.removeEventListener("keydown", handleKeyDown);
        };
    }, [isOpen]);

    const selectedOption = options.find((opt) => opt.value === value);
    const displayLabel = selectedOption ? selectedOption.label : placeholder;

    const handleSelect = (optionValue: T) => {
        onChange(optionValue);
        setIsOpen(false);
    };

    return (
        <div className={`relative inline-block text-left ${className}`} ref={dropdownRef}>
            <button
                type="button"
                onClick={() => !disabled && setIsOpen((prev) => !prev)}
                disabled={disabled}
                aria-haspopup="listbox"
                aria-expanded={isOpen}
                className={`flex items-center gap-2 transition-all border px-5 py-1.5 rounded-lg shadow-xs text-xs font-semibold focus:outline-none cursor-pointer disabled:opacity-50 disabled:cursor-not-allowed select-none ${buttonClassName}`}
                style={{
                    background: "var(--sf-surface-2)",
                    borderColor: "var(--sf-border)",
                    color: "var(--sf-text-2)",
                }}
            >
                {icon && <span className="shrink-0 flex items-center">{icon}</span>}
                <span className="truncate max-w-[180px]">{displayLabel}</span>
                <ChevronDown
                    className={`w-3.5 h-3.5 transition-transform duration-200 shrink-0 ${isOpen ? "rotate-180" : ""}`}
                    style={{ color: "var(--sf-muted)" }}
                />
            </button>

            {isOpen && (
                <div
                    role="listbox"
                    className={`absolute mt-1.5 min-w-[210px] w-max max-w-xs border rounded-xl shadow-xl py-1.5 z-50 ${align === "right" ? "right-0" : "left-0"
                        } ${menuClassName}`}
                    style={{
                        background: "var(--sf-surface)",
                        borderColor: "var(--sf-border-strong)",
                    }}
                >
                    {headerTitle && (
                        <div
                            className="px-3 py-1.5 text-[10px] font-bold uppercase tracking-wider border-b mb-1"
                            style={{ color: "var(--sf-muted)", borderColor: "var(--sf-border)" }}
                        >
                            {headerTitle}
                        </div>
                    )}

                    <div className={`overflow-y-auto ${maxMenuHeight}`}>
                        {options.map((option, index) => {
                            const isSelected = option.value === value;
                            return (
                                <button
                                    key={index}
                                    type="button"
                                    role="option"
                                    aria-selected={isSelected}
                                    onClick={() => handleSelect(option.value)}
                                    className="w-full flex items-center justify-between gap-3 px-3 py-2 text-xs text-left transition-colors cursor-pointer hover:opacity-90"
                                    style={
                                        isSelected
                                            ? {
                                                  background: "var(--sf-accent-soft)",
                                                  color: "var(--sf-accent)",
                                                  fontWeight: 600,
                                              }
                                            : {
                                                  color: "var(--sf-text-2)",
                                              }
                                    }
                                >
                                    <div className="flex items-center gap-2 min-w-0">
                                        {option.icon && (
                                            <span className="shrink-0" style={{ color: "var(--sf-muted)" }}>
                                                {option.icon}
                                            </span>
                                        )}
                                        <div className="flex flex-col min-w-0">
                                            <span className="truncate">{option.label}</span>
                                            {option.description && (
                                                <span className="text-[10px] truncate" style={{ color: "var(--sf-muted)" }}>
                                                    {option.description}
                                                </span>
                                            )}
                                        </div>
                                    </div>

                                    {isSelected && (
                                        <Check className="w-3.5 h-3.5 shrink-0" style={{ color: "var(--sf-accent)" }} />
                                    )}
                                </button>
                            );
                        })}
                    </div>
                </div>
            )}
        </div>
    );
}
