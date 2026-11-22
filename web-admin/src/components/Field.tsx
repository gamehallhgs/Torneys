import { useId, type InputHTMLAttributes } from 'react'
import { Input } from '@/components/ui/input'

interface FieldProps extends InputHTMLAttributes<HTMLInputElement> {
  label: string
  errors?: string[]
}

export function Field({ label, errors, ...input }: FieldProps) {
  const id = useId()
  return (
    <div className="flex flex-col gap-1">
      <label htmlFor={id} className="text-sm font-medium">
        {label}
      </label>
      <Input id={id} aria-invalid={errors?.length ? true : undefined} {...input} />
      {errors?.map((m) => (
        <p key={m} className="text-sm text-destructive">
          {m}
        </p>
      ))}
    </div>
  )
}
