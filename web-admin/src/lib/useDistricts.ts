import { useEffect, useState } from 'react'
import { geo, type GeoDistrict } from '@/lib/admin'

/** Distritos e concelhos (lista fixa). Se falhar, a lista fica vazia e os filtros por local simplesmente não aparecem. */
export function useDistricts(): GeoDistrict[] {
  const [districts, setDistricts] = useState<GeoDistrict[]>([])
  useEffect(() => {
    let stale = false
    geo
      .districts()
      .then((d) => {
        if (!stale) setDistricts(d)
      })
      .catch(() => undefined)
    return () => {
      stale = true
    }
  }, [])
  return districts
}
