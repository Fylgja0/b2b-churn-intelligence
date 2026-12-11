"use client";

import * as React from "react";
import { Eye, EyeOff } from "lucide-react";
import { Input } from "@/components/ui/input";
import { cn } from "@/lib/utils";

export interface AuthFormFieldProps {
  id: string;
  name: string;
  label: string;
  type: "email" | "password";
  value: string;
  onChange: (value: string) => void;
  autoComplete: string;
  placeholder?: string;
  helperText?: string;
  error?: string;
  disabled?: boolean;
  showPasswordToggle?: boolean;
}

export function AuthFormField({
  id,
  name,
  label,
  type,
  value,
  onChange,
  autoComplete,
  placeholder,
  helperText,
  error,
  disabled = false,
  showPasswordToggle = false,
}: AuthFormFieldProps) {
  const [isPasswordVisible, setIsPasswordVisible] = React.useState(false);

  const helperId = helperText ? `${id}-helper` : undefined;
  const errorId = error ? `${id}-error` : undefined;
  const describedBy =
    [helperId, errorId].filter(Boolean).join(" ") || undefined;

  const isPasswordField = type === "password";
  const resolvedType =
    isPasswordField && showPasswordToggle && isPasswordVisible ? "text" : type;

  return (
    <div className="space-y-1.5">
      <label
        htmlFor={id}
        className="block text-sm font-medium text-foreground"
      >
        {label}
      </label>

      <div className="relative">
        <Input
          id={id}
          name={name}
          type={resolvedType}
          value={value}
          onChange={(event) => onChange(event.target.value)}
          autoComplete={autoComplete}
          placeholder={placeholder}
          disabled={disabled}
          aria-invalid={Boolean(error)}
          aria-describedby={describedBy}
          className={cn(
            "h-9 bg-background",
            isPasswordField && showPasswordToggle && "pr-10"
          )}
        />

        {isPasswordField && showPasswordToggle ? (
          <button
            type="button"
            disabled={disabled}
            onClick={() => setIsPasswordVisible((prev) => !prev)}
            aria-label={
              isPasswordVisible ? "Parolayı gizle" : "Parolayı göster"
            }
            aria-pressed={isPasswordVisible}
            className="absolute inset-y-0 right-0 flex w-9 items-center justify-center rounded-r-lg text-muted-foreground transition-colors hover:text-foreground focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring disabled:pointer-events-none disabled:opacity-50"
          >
            {isPasswordVisible ? (
              <EyeOff className="size-4" aria-hidden="true" />
            ) : (
              <Eye className="size-4" aria-hidden="true" />
            )}
          </button>
        ) : null}
      </div>

      {helperText ? (
        <p id={helperId} className="text-xs text-muted-foreground">
          {helperText}
        </p>
      ) : null}

      {error ? (
        <p id={errorId} className="text-xs font-medium text-destructive">
          {error}
        </p>
      ) : null}
    </div>
  );
}
