import { Box, Typography } from '@mui/material'
import { alpha, type Theme } from '@mui/material/styles'

import type { ChargeBreakdown } from '../../api/billReviewApi'
import { CurrencyDisplay } from './CurrencyDisplay'

const fields: Array<[keyof ChargeBreakdown, string]> = [
  ['previousDue', 'Previous Due'], ['payments', 'Payments'], ['totalUsage', 'Total Usage'], ['idd', 'IDD'], ['roaming', 'Roaming'], ['vas', 'VAS'], ['discounts', 'Discounts'], ['billAdjustments', 'Bill Adjustments'], ['commitmentCharges', 'Commitment Charges'], ['latePaymentCharges', 'Late Payment Charges'], ['addToBill', 'Add To Bill'], ['instalmentPlans', 'Instalment Plans'], ['governmentTaxesLevies', 'Government Taxes / Levies'], ['vat', 'VAT'], ['chargesForBillPeriod', 'Charges For Bill Period'], ['totalDueAmount', 'Total Due'],
]

// Stronger than the theme's divider so the breakdown reads as a table, in light and dark mode.
const line = (theme: Theme) => alpha(theme.palette.text.primary, 0.28)
const stripe = (theme: Theme) => alpha(theme.palette.text.primary, 0.04)

// A bordered table: two columns from the sm breakpoint with a vertical line between them and every other row shaded.
// Rows have no gap so the lines run unbroken.
export function BillChargeBreakdown({ charges }: { charges: ChargeBreakdown }) {
  return (
    <Box sx={{ display: 'grid', gridTemplateColumns: { xs: '1fr', sm: '1fr 1fr' }, border: 1, borderBottom: 0, borderColor: line, borderRadius: 1, overflow: 'hidden' }}>
      {fields.map(([key, label], index) => {
        const rightColumn = index % 2 === 1
        const shaded = Math.floor(index / 2) % 2 === 1
        return (
          <Box
            key={key}
            sx={(theme) => ({
              display: 'flex', justifyContent: 'space-between', gap: 2, py: 1, px: 1.5, borderBottom: 1, borderColor: line(theme),
              bgcolor: shaded ? { sm: stripe(theme) } : undefined,
              ...(rightColumn ? { borderLeft: { xs: 0, sm: 1 }, borderLeftColor: line(theme) } : {}),
            })}
          >
            <Typography variant="body2" color="text.secondary">{label}</Typography>
            <Typography variant="body2" sx={{ whiteSpace: 'nowrap' }}><CurrencyDisplay value={charges[key]} /></Typography>
          </Box>
        )
      })}
    </Box>
  )
}
