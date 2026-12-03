import { Button, Divider, Paper, Stack } from '@mui/material'
import ClearIcon from '@mui/icons-material/Clear'
import type { ReactNode } from 'react'

// footer: more filters in the same card, below a divider (the Monthly Bill Review's Deduction Range).
export function FilterBar({ children, activeCount, onClear, footer }: { children: ReactNode; activeCount?: number; onClear?: () => void; footer?: ReactNode }) {
  return <Paper variant="outlined" sx={{ p: 2 }}>
    <Stack direction={{ xs: 'column', lg: 'row' }} spacing={1.5} sx={{ flexWrap: 'wrap', alignItems: { lg: 'center' } }}>
      {children}
      {Boolean(activeCount) && onClear && <Button size="small" onClick={onClear} startIcon={<ClearIcon fontSize="small" />}>Clear filters ({activeCount})</Button>}
    </Stack>
    {footer && <><Divider sx={{ my: 2 }} />{footer}</>}
  </Paper>
}
