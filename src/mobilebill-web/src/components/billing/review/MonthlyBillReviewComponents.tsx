import { Alert, Box, Button, Card, CardContent, Checkbox, Dialog, DialogActions, DialogContent, DialogTitle, Divider, Drawer, FormControl, FormControlLabel, InputLabel, ListItemText, MenuItem, Select, Stack, Table, TableBody, TableCell, TableFooter, TableHead, TableRow, TextField, Tooltip, Typography } from '@mui/material'
import type { SxProps, Theme } from '@mui/material/styles'
import DownloadIcon from '@mui/icons-material/Download'
import PictureAsPdfIcon from '@mui/icons-material/PictureAsPdf'
import { useState, type FormEvent, type ReactNode } from 'react'
import { Link as RouterLink } from 'react-router-dom'

import type { ReportFilters, ReportFormat } from '../../../api/billingApi'
import { assessMonthlyBill, bulkAssessMonthlyBills, type AssessmentRequest, type BulkAssessmentResult, type ReviewDetail, type ReviewRow, type ReviewSummary, type ReviewTotals } from '../../../api/billReviewApi'
import type { WorkflowCapabilities } from '../../../api/billWorkflowApi'
import type { PagedResponse } from '../../../api/types'
import { workflowStageLabel } from '../../../billing/workflowPresentation'
import { brandGradients, tableColors } from '../../../theme/theme'
import { formatCurrency, formatDateTime } from '../../../utils/formatters'
import { ApprovalTimeline } from '../ApprovalTimeline'
import { AuditTimeline } from '../AuditTimeline'
import { BatchStatusChip } from '../BatchStatusChip'
import { BillChargeBreakdown } from '../BillChargeBreakdown'
import { BillTrendSection } from './BillTrendSection'
import { ReportCategorySelect, ReportFactorySelect, ReportSectionSelect } from '../ReportFactorySelect'
import { ValidationLevelChip } from '../ValidationLevelChip'
import { FilterBar } from '../../common/FilterBar'
import { KpiCard } from '../../common/KpiCard'
import { SortableHeaderCell, TableEmptyRow } from '../../common/DataTable'
import { approvalRemarkNeedingComment, approvalRemarks, displayName, isApproval, reviewColumns, type MasterOption, type ReviewColumn, type SelectOption, type WorkflowDialogState } from './reviewPresentation'
const moneyColumns = new Set<keyof ReviewRow>(['creditLimit', 'monthlyRental', 'actualBill', 'variance', 'calculatedExcess', 'finalDeduction'])
// A By Company row deducts nothing from the employee, but the amount the company absorbs is shown in the column.
function FinalDeductionCell({ row }: { row: ReviewRow }) {
  if (row.responsibility !== 'ByCompany') return <>{formatCurrency(row.finalDeduction)}</>
  return <>{formatCurrency(row.calculatedExcess)} <Typography component="span" variant="caption" color="text.secondary">(Company)</Typography></>
}
const excessOnlyMinimum = '0.01'
const filterDefaults: Record<string, string> ={ search: '', factoryCode: '', departmentCode: '', sectionCode: '', categoryCode: '', responsibility: '', exception: 'All', calculatedExcessMin: '', calculatedExcessMax: '' }

export function ReviewHeader({ summary, period }: { summary?: ReviewSummary; period: string }) {
  return <Box><Typography component="h1" variant="h4">Monthly Bill Review</Typography><Stack direction={{ xs: 'column', sm: 'row' }} spacing={1} sx={{ mt: 0.5, alignItems: { sm: 'center' }, flexWrap: 'wrap' }}><Typography color="text.secondary">Billing Period: {period} · Provider: {summary?.provider ?? '—'} · Corporate Code: {summary?.corporateCode ?? '—'}</Typography>{summary && <><BatchStatusChip status={summary.batchStatus} /><ValidationLevelChip level={summary.validationLevel} /></>}</Stack>{summary?.batchStatus === 'Locked' && <Alert severity="info" sx={{ mt: 1 }}><strong>Locked Billing Period</strong> — billing details remain available in read-only mode.</Alert>}</Box>
}

export function ReviewKpis({ summary }: { summary: ReviewSummary }) {
  // Amounts in one row (4) and counts in another (5) so the nine cards form two even rows instead of leaving one orphaned.
  const amounts: Array<[string, string]> = [['Total Actual Bill', formatCurrency(summary.totalActualBill)], ['Total Calculated Excess', formatCurrency(summary.totalCalculatedExcess)], ['Deduction from Employees', formatCurrency(summary.totalFinalDeduction)], ['Company Responsibility Amount', formatCurrency(summary.companyResponsibilityAmount)]]
  const counts: Array<[string, number]> = [['Total Accounts', summary.totalAccounts], ['Exception Count', summary.exceptionCount], ['Unmatched Count', summary.unmatchedCount], ['Assigned Count', summary.assessedCount], ['Unassigned Count', summary.unassessedCount]]
  const grid = (columns: number) => ({ display: 'grid', gridTemplateColumns: { xs: 'repeat(2, minmax(0, 1fr))', md: `repeat(${columns}, minmax(0, 1fr))` }, gap: 2 })
  return <Box sx={{ display: 'grid', gap: 2 }}>
    <Box sx={grid(4)}>{amounts.map(([label, value]) => <KpiCard key={label} label={label} value={value} />)}</Box>
    <Box sx={grid(5)}>{counts.map(([label, value]) => <KpiCard key={label} label={label} value={value} />)}</Box>
  </Box>
}

// onExcessOnlyChange: told when Numbers with Deduction is switched on or off, so the page can sort by the deduction.
// One card: the filter fields spread evenly across the top row, then a divider and the Deduction Range row.
// The report variant (Monthly Bill Report > Open Report) has no Exception filter and lets several categories be ticked.
// deductionAction is shown at the right end of the Deduction Range row (the report's deduction Excel download).
export function ReviewFilters({ filters, options, onChange, onExcessOnlyChange, variant = 'review', deductionAction }: { filters: Record<string, string>; options: { factories: MasterOption[]; departments: MasterOption[]; sections?: MasterOption[]; categories: MasterOption[] }; onChange: (key: string, value: string) => void; onExcessOnlyChange?: (excessOnly: boolean) => void; variant?: 'review' | 'report'; deductionAction?: ReactNode }) {
  // Sections narrow to the chosen department.
  const sections = (options.sections ?? []).filter(section => !filters.departmentCode || section.departmentCode === filters.departmentCode)
  const activeCount = Object.entries(filterDefaults).filter(([key, fallback]) => (filters[key] ?? fallback) !== fallback).length
  const clear = () => Object.entries(filterDefaults).forEach(([key, fallback]) => onChange(key, fallback))
  // Calculated excess is in cents, so a minimum of 0.01 keeps exactly the numbers that have an excess.
  const excessOnly = filters.calculatedExcessMin === excessOnlyMinimum && !filters.calculatedExcessMax
  const toggleExcessOnly = () => { onChange('calculatedExcessMin', excessOnly ? '' : excessOnlyMinimum); onChange('calculatedExcessMax', ''); onExcessOnlyChange?.(!excessOnly) }
  const report = variant === 'report'
  // The search box is a little wider than the drop-downs; the rest share the row equally.
  const others = report ? 5 : 6
  const grid = { flex: 1, minWidth: 0, width: '100%', display: 'grid', gap: 1.5, gridTemplateColumns: { xs: 'minmax(0, 1fr)', sm: 'repeat(2, minmax(0, 1fr))', md: `repeat(${report ? 3 : 4}, minmax(0, 1fr))`, lg: `minmax(0, 1.6fr) repeat(${others}, minmax(0, 1fr))` } }
  const deductionRange = <Stack direction={{ xs: 'column', md: 'row' }} useFlexGap sx={{ gap: 1.5, flexWrap: 'wrap', alignItems: { md: 'center' } }}>
    <Typography variant="subtitle2" sx={{ fontWeight: 600, whiteSpace: 'nowrap', minWidth: { md: 120 } }}>Deduction Range</Typography>
    <TextField size="small" label="Min Deduction" type="number" value={filters.calculatedExcessMin ?? ''} onChange={event => onChange('calculatedExcessMin', event.target.value)} sx={{ width: { xs: '100%', md: 170 } }} slotProps={{ htmlInput: { min: 0, step: '0.01' } }} />
    <TextField size="small" label="Max Deduction" type="number" value={filters.calculatedExcessMax ?? ''} onChange={event => onChange('calculatedExcessMax', event.target.value)} sx={{ width: { xs: '100%', md: 170 } }} slotProps={{ htmlInput: { min: 0, step: '0.01' } }} />
    <Button variant={excessOnly ? 'contained' : 'outlined'} aria-pressed={excessOnly} onClick={toggleExcessOnly} sx={{ whiteSpace: 'nowrap' }}>{excessOnly ? 'Showing Numbers with Deduction' : 'Numbers with Deduction'}</Button>
    {deductionAction && <Box sx={{ ml: { md: 'auto' } }}>{deductionAction}</Box>}
  </Stack>
  return <FilterBar activeCount={activeCount} onClear={clear} footer={deductionRange}>
    <Box sx={grid}>
      <TextField size="small" fullWidth label="Search mobile / EPF / employee / calling name" value={filters.search ?? ''} onChange={event => onChange('search', event.target.value)} />
      <MasterFilter label="Factory" fullWidth value={filters.factoryCode ?? ''} onChange={value => onChange('factoryCode', value)} options={options.factories} />
      <MasterFilter label="Department" fullWidth value={filters.departmentCode ?? ''} onChange={value => { onChange('departmentCode', value); onChange('sectionCode', '') }} options={options.departments} />
      <MasterFilter label="Section" fullWidth value={filters.sectionCode ?? ''} onChange={value => onChange('sectionCode', value)} options={sections} />
      {report
        ? <MasterMultiFilter label="Category" value={filters.categoryCode ?? ''} onChange={value => onChange('categoryCode', value)} options={options.categories} />
        : <MasterFilter label="Category" fullWidth value={filters.categoryCode ?? ''} onChange={value => onChange('categoryCode', value)} options={options.categories} />}
      <FilterSelect label="Responsibility" fullWidth value={filters.responsibility ?? ''} onChange={value => onChange('responsibility', value)} options={[['', 'All responsibilities'], ['Unassessed', 'Unassigned'], ['ByUser', 'By User'], ['ByCompany', 'By Company']]} />
      {!report && <FilterSelect label="Exception" fullWidth value={filters.exception ?? 'All'} onChange={value => onChange('exception', value)} options={[['All', 'All exceptions'], ['HasException', 'Has exception'], ['NoException', 'No exception']]} />}
    </Box>
  </FilterBar>
}

// Frozen columns: the checkbox, Mobile and Calling Name stay on the left when the table scrolls sideways. EPF and Name slide
// under Mobile, then Calling Name locks in beside it. The checkbox and Mobile columns have fixed widths so the offsets are exact.
const checkboxWidth = 56
const mobileWidth = 130
const callingNameLeft = checkboxWidth + mobileWidth
const frozenLeft: Partial<Record<ReviewColumn['key'], number>> = { mobileNumber: checkboxWidth, callingName: callingNameLeft }
const frozenWidth: Partial<Record<ReviewColumn['key'], number>> = { mobileNumber: mobileWidth }
type SxFunction = Extract<SxProps<Theme>, (theme: Theme) => unknown>
const layer = (color: string) => `linear-gradient(${color}, ${color})`
// The page background behind the table, with an optional colour over it. Fixed to the screen like the page's own, so a frozen
// cell shows exactly what a transparent cell shows. (The colour layers are solid, so fixing them changes nothing.)
const overPage = (page: string, color?: string) => ({ backgroundImage: [...(color ? [layer(color)] : []), page].join(', '), backgroundAttachment: 'fixed' })
type FrozenSurface = 'body' | 'head' | 'foot'
// This table's header is white like the card (other tables keep the theme's grey header). A sortable heading is shaded on
// hover over the white, so the header stays opaque above the rows scrolling beneath it.
function headerCell(hoverable: boolean): SxFunction {
  return theme => {
    const palette = (theme.vars ?? theme).palette
    return { backgroundColor: palette.background.paper, ...(hoverable ? { '&:hover': { backgroundColor: palette.background.paper, backgroundImage: layer(palette.action.hover) } } : {}) }
  }
}
// Frozen cells must be opaque or the columns scrolling beneath show through, so each paints what the other cells show:
// body rows the page background (plus the row's tint, or the hover colour), the header and the TOTAL row white.
// Layers: body 1, header and footer 3 (above the other sticky header/footer cells at 2).
function frozenCell(left: number, zIndex: number, surface: FrozenSurface, options: { width?: number; edge?: boolean; tint?: string } = {}): SxFunction {
  return theme => {
    const palette = (theme.vars ?? theme).palette
    const background = surface === 'body'
      ? {
          backgroundColor: palette.background.default, ...overPage(brandGradients.page, options.tint),
          ...theme.applyStyles('dark', overPage(brandGradients.pageDark, options.tint)),
          'tr:hover > &': { backgroundColor: tableColors.rowHover.light, backgroundImage: 'none', ...theme.applyStyles('dark', overPage(brandGradients.pageDark, tableColors.rowHover.dark)) },
        }
      // Header cells already paint themselves white (headerCell).
      : surface === 'head' ? {} : { backgroundColor: palette.background.paper }
    return {
      position: 'sticky', left, zIndex, ...background,
      ...(options.width ? { boxSizing: 'border-box', width: options.width, minWidth: options.width, maxWidth: options.width, overflow: 'hidden', textOverflow: 'ellipsis' } : {}),
      // A shadow rather than a border: collapsed table borders stay behind when a sticky cell moves.
      ...(options.edge ? { boxShadow: `inset -1px 0 0 ${palette.divider}` } : {}),
    }
  }
}
function frozenColumnCell(key: ReviewColumn['key'], zIndex: number, surface: FrozenSurface, options: { tint?: string } = {}): SxFunction[] {
  const left = frozenLeft[key]
  return left === undefined ? [] : [frozenCell(left, zIndex, surface, { ...options, width: frozenWidth[key], edge: key === 'callingName' })]
}

export function ReviewTable({ rows, totals, loading, sort, direction, selectable, selectedIds, allOnPageSelected, onToggleRow, onToggleAllOnPage, onSort, onOpen }: { rows?: PagedResponse<ReviewRow>; totals?: ReviewTotals; loading: boolean; sort: string; direction: string; selectable: boolean; selectedIds: Set<string>; allOnPageSelected: boolean; onToggleRow: (id: string) => void; onToggleAllOnPage: () => void; onSort: (column: ReviewColumn) => void; onOpen: (row: ReviewRow) => void }) {
  const someOnPageSelected = !allOnPageSelected && (rows?.items.some(row => selectedIds.has(row.id)) ?? false)
  return <Box aria-label="Monthly bill rows scroll area" sx={{ maxWidth: '100%', overflow: 'auto', maxHeight: 'calc(100vh - 220px)', minHeight: 240, border: 1, borderColor: 'divider', borderRadius: 2, opacity: loading ? 0.5 : 1, pointerEvents: loading ? 'none' : undefined, transition: 'opacity 150ms' }} aria-busy={loading}><Table stickyHeader size="small" aria-label="Monthly bill review rows" sx={{ minWidth: 1900 }}><TableHead><TableRow><TableCell padding="checkbox" sx={[headerCell(false), frozenCell(0, 3, 'head', { width: checkboxWidth })]}><Checkbox slotProps={{ input: { 'aria-label': 'Select all rows' } }} checked={allOnPageSelected} indeterminate={someOnPageSelected} disabled={!selectable || !rows?.items.length} onChange={onToggleAllOnPage} /></TableCell>{reviewColumns.map(column => <SortableHeaderCell key={column.key} label={column.label} sortable={Boolean(column.sortKey)} active={sort === column.sortKey} direction={direction === 'asc' ? 'asc' : 'desc'} onClick={() => onSort(column)} sx={[headerCell(Boolean(column.sortKey)), ...frozenColumnCell(column.key, 3, 'head')]} />)}</TableRow></TableHead><TableBody>{rows?.items.map(row => <ReviewTableRow key={row.id} row={row} selected={selectedIds.has(row.id)} selectable={selectable} onToggle={() => onToggleRow(row.id)} onOpen={() => onOpen(row)} />)}{!loading && rows?.items.length === 0 && <TableEmptyRow colSpan={reviewColumns.length + 1} message="No monthly bill rows match the selected filters." />}</TableBody>{totals && totals.count > 0 && <ReviewTotalsRow totals={totals} />}</Table></Box>
}

// The TOTAL row, pinned to the bottom of the scroll area. The server adds up every row matching the filters; the cells
// sit under their columns, and Final Deduction is split the way the rows show it (employee deduction, then the company's share).
const totalColumns: Partial<Record<ReviewColumn['key'], keyof ReviewTotals>> = { creditLimit: 'creditLimit', monthlyRental: 'monthlyRental', actualBill: 'actualBill', variance: 'variance', calculatedExcess: 'calculatedExcess' }
function ReviewTotalsRow({ totals }: { totals: ReviewTotals }) {
  const firstTotal = reviewColumns.findIndex(column => column.key === 'creditLimit')
  const callingName = reviewColumns.findIndex(column => column.key === 'callingName')
  const cell = { position: 'sticky', bottom: 0, zIndex: 2, bgcolor: 'background.paper', borderTop: 2, borderTopColor: 'divider', borderBottom: 0, color: 'text.primary', fontSize: '0.875rem', fontWeight: 700, whiteSpace: 'nowrap' } as const
  const scope = totals.count === totals.batchCount ? `All ${totals.count.toLocaleString()} numbers` : `${totals.count.toLocaleString()} of ${totals.batchCount.toLocaleString()} numbers`
  // "TOTAL" sits under the frozen checkbox and Mobile columns and the count under the frozen Calling Name, so both stay in view.
  return <TableFooter><TableRow aria-label="Totals of the filtered rows">
    <TableCell colSpan={2} sx={[cell, frozenCell(0, 3, 'foot')]}>TOTAL</TableCell>
    <TableCell colSpan={callingName - 1} sx={cell} />
    <TableCell sx={[cell, frozenCell(callingNameLeft, 3, 'foot', { edge: true })]}><Typography component="span" variant="body2" color="text.secondary">{scope}</Typography></TableCell>
    <TableCell colSpan={firstTotal - callingName - 1} sx={cell} />
    {reviewColumns.slice(firstTotal).map(column => {
      const key = totalColumns[column.key]
      if (key) return <TableCell key={column.key} sx={{ ...cell, ...(column.key === 'calculatedExcess' && totals.calculatedExcess > 0 ? { color: 'warning.main' } : {}) }}>{formatCurrency(totals[key])}</TableCell>
      if (column.key === 'responsibility') return <TableCell key={column.key} sx={cell}>{totals.unassessedCount > 0 && <Typography component="span" variant="body2" color="warning.main" sx={{ fontWeight: 600 }}>{totals.unassessedCount.toLocaleString()} Unassessed</Typography>}</TableCell>
      if (column.key === 'finalDeduction') return <TableCell key={column.key} sx={cell}>{formatCurrency(totals.deductedFromEmployees)}{totals.borneByCompany > 0 && <Typography component="span" variant="caption" color="text.secondary" sx={{ ml: 0.75 }}>+ {formatCurrency(totals.borneByCompany)} (Company)</Typography>}</TableCell>
      return <TableCell key={column.key} sx={cell} />
    })}
  </TableRow></TableFooter>
}

// Long designations are cut at a fixed width with "…"; hovering shows the full text.
const truncatedColumnWidths: Partial<Record<ReviewColumn['key'], number>> = { designation: 260 }

// The name column is exactly as wide as the longest name (width 1% with no wrapping shrinks it to its content).

function TruncatedCell({ text, width, onHoverChange }: { text?: string | null; width: number; onHoverChange: (hovering: boolean) => void }) {
  if (!text) return <>—</>
  return <Tooltip title={text} placement="top-start" enterDelay={300}>
    <Box component="span" onMouseEnter={() => onHoverChange(true)} onMouseLeave={() => onHoverChange(false)} sx={{ display: 'block', width, overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' }}>{text}</Box>
  </Tooltip>
}

// Hovering a row with a deduction (Calculated Excess above 0) shows it and who bears it, including over the name; it stays hidden
// over a designation, which shows its own full-text popup.
// The row tracks the pointer itself so the popup always closes when the pointer leaves, whichever cell it leaves from.
function ReviewTableRow({ row, selected, selectable, onToggle, onOpen }: { row: ReviewRow; selected: boolean; selectable: boolean; onToggle: () => void; onOpen: () => void }) {
  const [hovering, setHovering] = useState(false)
  const [deductionPopupBlocked, setDeductionPopupBlocked] = useState(false)
  // The calling name heads the popup (without one, the displayed name), then the factory code and department.
  const organisation = [row.factoryCode?.trim() || row.factory, row.department].filter(Boolean).join(' - ')
  const deductionPopup = <><div style={{ fontWeight: 700 }}>{row.callingName?.trim() || displayName(row)}</div>{organisation && <div>{organisation}</div>}<div>Deduction: {formatCurrency(row.calculatedExcess)}</div><div>Deduction Status: {displayResponsibility(row.responsibility ?? undefined)}</div></>
  const tint = row.calculatedExcess > 0 ? 'rgba(255, 201, 40, 0.22)' : row.hasException ? 'rgba(237, 108, 2, 0.08)' : undefined
  return <Tooltip title={deductionPopup} followCursor describeChild open={hovering && !deductionPopupBlocked && row.calculatedExcess > 0} disableHoverListener disableFocusListener disableTouchListener>
    <TableRow hover onClick={onOpen} onMouseEnter={() => setHovering(true)} onMouseLeave={() => { setHovering(false); setDeductionPopupBlocked(false) }} sx={{ cursor: 'pointer', bgcolor: tint }}>
      <TableCell padding="checkbox" onClick={event => event.stopPropagation()} sx={[{ borderLeft: '4px solid', borderLeftColor: row.hasException ? 'warning.main' : row.calculatedExcess > 0 ? '#F39A18' : 'transparent' }, frozenCell(0, 1, 'body', { width: checkboxWidth, tint })]}><Checkbox slotProps={{ input: { 'aria-label': `Select ${row.mobileNumber}` } }} checked={selected} disabled={!selectable} onChange={onToggle} /></TableCell>
      {reviewColumns.map(column => <TableCell key={column.key} sx={[{ whiteSpace: 'nowrap', ...(truncatedColumnWidths[column.key] ? { width: truncatedColumnWidths[column.key], maxWidth: truncatedColumnWidths[column.key] } : {}), ...(column.key === 'employeeName' ? { width: '1%' } : {}), ...(column.key === 'calculatedExcess' && row.calculatedExcess > 0 ? { fontWeight: 700, color: 'warning.main' } : {}) }, ...frozenColumnCell(column.key, 1, 'body', { tint })]}>{column.key === 'finalDeduction' ? <FinalDeductionCell row={row} /> : moneyColumns.has(column.key) ? formatCurrency(row[column.key] as number) : column.key === 'responsibility' ? row.responsibility ?? 'Unassessed' : column.key === 'employeeName' ? displayName(row) : truncatedColumnWidths[column.key] ? <TruncatedCell text={row[column.key] as string | null} width={truncatedColumnWidths[column.key]!} onHoverChange={setDeductionPopupBlocked} /> : String(row[column.key] ?? '—')}</TableCell>)}
    </TableRow>
  </Tooltip>
}

export function BulkAssignBar({ selectedCount, matchingCount, selectable, selectingAll, onSelectAllMatching, onClear, onAssign }: { selectedCount: number; matchingCount: number; selectable: boolean; selectingAll?: boolean; onSelectAllMatching: () => void; onClear: () => void; onAssign: () => void }) {
  if (selectedCount === 0 || !selectable) return null
  return <Card sx={{ bgcolor: 'primary.light' }}><CardContent sx={{ display: 'flex', flexWrap: 'wrap', alignItems: 'center', gap: 2, '&:last-child': { pb: 2 } }}>
    <Typography variant="body2" sx={{ fontWeight: 600 }}>{selectedCount} selected</Typography>
    {selectedCount < matchingCount && <Button size="small" disabled={selectingAll} onClick={onSelectAllMatching}>{selectingAll ? 'Selecting…' : `Select all ${matchingCount} matching filters`}</Button>}
    <Button size="small" onClick={onClear}>Clear selection</Button>
    <Button variant="contained" size="small" onClick={onAssign} sx={{ ml: 'auto' }}>Assign Responsibility</Button>
  </CardContent></Card>
}

export function BulkAssignDialog({ open, selectedIds, mobileNumberById, onClose, onCompleted }: { open: boolean; selectedIds: string[]; mobileNumberById: Record<string, string>; onClose: () => void; onCompleted: () => void }) {
  const [responsibility, setResponsibility] = useState<'ByUser' | 'ByCompany' | ''>('')
  const [reason, setReason] = useState('')
  const [error, setError] = useState<string>()
  const [saving, setSaving] = useState(false)
  const [result, setResult] = useState<BulkAssessmentResult>()
  const reset = () => { setResponsibility(''); setReason(''); setError(undefined); setResult(undefined) }
  const close = () => { reset(); onClose() }
  const submit = async () => {
    if (!responsibility) return
    setSaving(true); setError(undefined)
    try { setResult(await bulkAssessMonthlyBills({ monthlyBillIds: selectedIds, responsibility, reason: reason.trim() || null })) }
    catch (reason_) { setError(reason_ instanceof Error ? reason_.message : 'Unable to apply the bulk assignment.') }
    finally { setSaving(false) }
  }
  const finish = () => { reset(); onCompleted() }
  return <Dialog open={open} onClose={close} fullWidth maxWidth="sm" aria-labelledby="bulk-assign-dialog-title"><DialogTitle id="bulk-assign-dialog-title">Assign Responsibility to {selectedIds.length} bill{selectedIds.length === 1 ? '' : 's'}</DialogTitle><DialogContent><Stack spacing={2} sx={{ pt: 1 }}>
    {!result && <>
      <Typography variant="body2" color="text.secondary">The deduction for each bill is set automatically — 0.00 for By Company, or that bill's own Calculated Excess for By User. Use the row-level detail panel for a custom deduction amount instead.</Typography>
      <FilterSelect label="Responsibility" value={responsibility} onChange={value => setResponsibility(value as 'ByUser' | 'ByCompany')} options={[["", 'Select responsibility'], ['ByUser', 'By User'], ['ByCompany', 'By Company']]} />
      <TextField label="Reason / Remark" multiline minRows={2} value={reason} onChange={event => setReason(event.target.value)} helperText="Saved as the remark on every selected bill. Required for any selected bill that is already assessed and would change." />
      {error && <Alert severity="error">{error}</Alert>}
    </>}
    {result && <>
      <Alert severity={result.failureCount === 0 ? 'success' : 'warning'}>{result.successCount} succeeded, {result.failureCount} failed.</Alert>
      {result.items.filter(item => !item.success).map(item => <Typography key={item.monthlyBillId} variant="body2" color="text.secondary">{mobileNumberById[item.monthlyBillId] ?? item.monthlyBillId}: {item.error}</Typography>)}
    </>}
  </Stack></DialogContent><DialogActions>
    {!result && <><Button onClick={close}>Cancel</Button><Button variant="contained" disabled={!responsibility || saving} onClick={() => void submit()}>{saving ? 'Applying…' : 'Apply'}</Button></>}
    {result && <Button variant="contained" onClick={finish}>Close</Button>}
  </DialogActions></Dialog>
}

export function BillDetailDrawer({ batchId, detail, batchStatus, canAssess = true, onClose, onSaved }: { batchId?: string; detail?: ReviewDetail; batchStatus?: string; canAssess?: boolean; onClose: () => void; onSaved: () => Promise<void> }) {
  return <Drawer anchor="right" open={Boolean(detail)} onClose={onClose} sx={theme => ({ zIndex: theme.zIndex.drawer + 2 })} slotProps={{ paper: { sx: { width: { xs: '100%', sm: 'min(680px, 92vw)' }, p: { xs: 2, sm: 3 } } } }}>{detail && <Stack spacing={2}><Typography variant="h5">{detail.row.mobileNumber}</Typography>
    <Section title="Employee Snapshot"><SectionValues values={{ EPF: detail.row.employeeEpf, Name: detail.row.employeeName, 'Name With Initials': detail.row.nameWithInitials || '—', 'Calling Name': detail.row.callingName, Category: detail.row.category, Designation: detail.row.designation, Factory: detail.row.factory, Department: detail.row.department, Section: detail.row.section || '—', 'Sub Section': detail.row.subSection || '—' }} /></Section>
    {batchId && <BillTrendSection key={detail.row.id} batchId={batchId} rowId={detail.row.id} />}
    <Section title="Allocation Snapshot"><SectionValues values={{ Package: detail.row.packageCode || '—', 'Credit Limit': formatCurrency(detail.row.creditLimit), 'Monthly Rental': formatCurrency(detail.row.monthlyRental) }} /></Section>
    <Section title="PDF Charge Breakdown"><BillChargeBreakdown charges={detail.charges} /></Section>
    <Section title="Calculation"><SectionValues values={{ 'Actual Bill': formatCurrency(detail.row.actualBill), 'Available Entitlement': formatCurrency(detail.row.availableEntitlement), Variance: formatCurrency(detail.row.variance), 'Calculated Excess': formatCurrency(detail.row.calculatedExcess), Responsibility: displayResponsibility(detail.row.responsibility), 'Final Deduction': detail.row.responsibility === 'ByCompany' ? `${formatCurrency(detail.row.calculatedExcess)} (borne by company)` : formatCurrency(detail.row.finalDeduction), Reason: detail.row.remark || 'None' }} /></Section>
    <Section title="Assessment"><SectionValues values={{ 'Assessed By': detail.assessedBy ?? 'Not assessed', 'Assessed At': detail.assessedAt ? formatDateTime(detail.assessedAt) : 'Not assessed', 'Deduction Override Reason': detail.deductionOverrideReason ?? 'None'}} />{batchStatus === 'Locked' ? <Alert severity="info" sx={{ mt: 1 }}>Assessment is read-only because this billing batch is locked.</Alert> : !canAssess ? <Alert severity="info" sx={{ mt: 1 }}>Your role can view assessments but not change them.</Alert> : <AssessmentSection key={detail.row.id} detail={detail} onSaved={onSaved} />}</Section>
    <Section title="Exceptions"><TextTimeline entries={detail.exceptions} empty="None" /></Section>
    <Section title="Approval History"><TextTimeline entries={detail.approvalHistory} empty="No approval history yet" /></Section>
    <Section title="Audit History"><AuditTimeline entries={detail.auditHistory} /></Section>
  </Stack>}</Drawer>
}

function AssessmentSection({ detail, onSaved }: { detail: ReviewDetail; onSaved: () => Promise<void> }) {
  const initialResponsibility = detail.row.responsibility === 'ByUser' || detail.row.responsibility === 'ByCompany' ? detail.row.responsibility : ''
  const [responsibility, setResponsibility] = useState<'ByUser' | 'ByCompany' | ''>(initialResponsibility)
  const [finalDeduction, setFinalDeduction] = useState(String(detail.row.finalDeduction))
  const [reason, setReason] = useState('')
  const [error, setError] = useState<string>()
  const [saving, setSaving] = useState(false)
  const chooseResponsibility = (value: 'ByUser' | 'ByCompany') => { setResponsibility(value); setFinalDeduction(String(value === 'ByCompany' ? 0 : detail.row.calculatedExcess)); setError(undefined) }
  const submit = async (event: FormEvent) => {
    event.preventDefault(); setError(undefined)
    if (!responsibility) { setError('Select a responsibility.'); return }
    const deduction = Number(finalDeduction)
    if (!Number.isFinite(deduction) || deduction < 0 || deduction > detail.row.calculatedExcess) { setError(`Final deduction must be between 0.00 and ${detail.row.calculatedExcess.toFixed(2)}.`); return }
    if (responsibility === 'ByCompany' && deduction !== 0) { setError('By Company assessments must have a final deduction of 0.00.'); return }
    if (responsibility === 'ByUser' && deduction !== detail.row.calculatedExcess && !reason.trim()) { setError('Enter an override reason when the deduction differs from Calculated Excess.'); return }
    if (detail.assessedAt && (responsibility !== detail.row.responsibility || deduction !== detail.row.finalDeduction) && !reason.trim()) { setError('Enter a reason when changing an existing assessment.'); return }
    const request: AssessmentRequest = { responsibility, finalDeduction: deduction, reason: reason.trim() || null }
    setSaving(true)
    try { await assessMonthlyBill(detail.row.id, request); await onSaved() }
    catch (problem) { setError(message(problem, 'Unable to save the assessment.')) }
    finally { setSaving(false) }
  }
  return <Box component="form" aria-label="Monthly bill assessment" onSubmit={event => void submit(event)} sx={{ mt: 1 }}><Stack spacing={1.5}><FilterSelect label="Responsibility" value={responsibility} onChange={value => chooseResponsibility(value as 'ByUser' | 'ByCompany')} options={[["", 'Select responsibility'], ['ByUser', 'By User'], ['ByCompany', 'By Company']]} /><TextField label="Final Deduction" type="number" value={finalDeduction} disabled={responsibility === 'ByCompany'} onChange={event => setFinalDeduction(event.target.value)} slotProps={{ htmlInput: { min: 0, max: detail.row.calculatedExcess, step: '0.01' } }} /><TextField label="Reason / Remark" multiline minRows={2} value={reason} onChange={event => setReason(event.target.value)} helperText="Saved as this bill's remark in the snapshot and reports. Required for deduction overrides and reassessments." />{error && <Alert severity="error">{error}</Alert>}<Button type="submit" variant="contained" disabled={saving}>{saving ? 'Saving…' : 'Save Assessment'}</Button></Stack></Box>
}

export function WorkflowActions({ status, capabilities, disabled, onOpen, onLock }: { status?: string; capabilities?: WorkflowCapabilities; disabled: boolean; onOpen: (state: WorkflowDialogState) => void; onLock: () => void }) {
  if (!status || capabilities?.status !== status) return null
  if (status === 'Validated' && capabilities.canSubmit) return <Button variant="contained" disabled={disabled} onClick={() => onOpen({ kind: 'submit', title: 'Submit for IT Review', commentRequired: false })}>Submit for IT Review</Button>
  if (status === 'Completed' && capabilities.canLock) return <Button variant="contained" color="warning" disabled={disabled} onClick={onLock}>Lock Billing Period</Button>
  if (!['ITReview', 'HRApproval', 'FinanceApproval'].includes(status)) return null
  const stage = workflowStageLabel(status)
  return <Stack direction={{ xs: 'column', sm: 'row' }} spacing={1}>
    {capabilities.canApprove && <Button variant="contained" disabled={disabled} onClick={() => onOpen({ kind: 'decision', action: 'Approve', title: `Approve ${stage}`, commentRequired: false })}>Approve {stage}</Button>}
    {capabilities.canReturnForCorrection && <Button disabled={disabled} onClick={() => onOpen({ kind: 'decision', action: 'ReturnForCorrection', title: `Return ${stage} for Correction`, commentRequired: true })}>Return {stage} for Correction</Button>}
    {capabilities.canReject && <Button color="error" disabled={disabled} onClick={() => onOpen({ kind: 'decision', action: 'Reject', title: `Reject ${stage}`, commentRequired: true })}>Reject {stage}</Button>}
  </Stack>
}

export function WorkflowActionDialog({ state, comment, remark, error, saving, onComment, onRemark, onCancel, onConfirm }: { state?: WorkflowDialogState; comment: string; remark: string; error?: string; saving: boolean; onComment: (value: string) => void; onRemark: (value: string) => void; onCancel: () => void; onConfirm: () => void }) {
  const approving = isApproval(state)
  const commentRequired = state?.commentRequired || (approving && remark === approvalRemarkNeedingComment)
  return <Dialog open={Boolean(state)} onClose={onCancel} fullWidth maxWidth="sm" aria-labelledby="workflow-dialog-title"><DialogTitle id="workflow-dialog-title">{state?.title}</DialogTitle><DialogContent>
    {approving && <FormControl fullWidth margin="dense" required><InputLabel id="approval-remark-label">Approval Remark</InputLabel><Select labelId="approval-remark-label" label="Approval Remark" value={remark} onChange={event => onRemark(event.target.value)}>{approvalRemarks.map(option => <MenuItem key={option} value={option}>{option}</MenuItem>)}</Select></FormControl>}
    <TextField autoFocus={!approving} fullWidth multiline minRows={3} margin="dense" label={state?.commentRequired ? 'Reason' : approving && commentRequired ? 'Conditions' : 'Comment'} required={commentRequired} value={comment} onChange={event => onComment(event.target.value)} helperText={state?.commentRequired ? 'A meaningful reason is required.' : commentRequired ? 'Write the conditions of this approval.' : 'Optional'} />{error && <Alert severity="error" sx={{ mt: 1 }}>{error}</Alert>}</DialogContent><DialogActions><Button onClick={onCancel}>Cancel</Button><Button variant="contained" disabled={saving} onClick={onConfirm}>{state?.kind === 'submit' ? 'Confirm Submit' : 'Confirm Action'}</Button></DialogActions></Dialog>
}

export type WorkflowFailure = { title: string; message: string }

// A refused submission, approval or lock, shown in a pop-up so it cannot be missed. When the server names unassigned
// numbers or numbers without a responsibility, the dialog offers the way to fix them.
export function WorkflowErrorDialog({ failure, exceptionReviewPath, onShowUnassigned, onClose }: { failure?: WorkflowFailure; exceptionReviewPath: string; onShowUnassigned: () => void; onClose: () => void }) {
  const unassignedNumbers = /in Exception Review are not assigned/i.test(failure?.message ?? '')
  const noResponsibility = /no responsibility assigned/i.test(failure?.message ?? '')
  // The server joins several problems into one message; show each on its own line.
  const problems = (failure?.message ?? '').split(/(?<=submitting for IT review\.)\s+/).filter(Boolean)
  return <Dialog open={Boolean(failure)} onClose={onClose} fullWidth maxWidth="sm" aria-labelledby="workflow-error-title">
    <DialogTitle id="workflow-error-title">{failure?.title}</DialogTitle>
    <DialogContent><Stack spacing={1}>{problems.map(problem => <Alert key={problem} severity="error">{problem}</Alert>)}</Stack></DialogContent>
    <DialogActions>
      {unassignedNumbers && <Button component={RouterLink} to={exceptionReviewPath} onClick={onClose}>Open Exception Review</Button>}
      {noResponsibility && <Button onClick={() => { onShowUnassigned(); onClose() }}>Show Unassigned Numbers</Button>}
      <Button variant="contained" onClick={onClose}>Close</Button>
    </DialogActions>
  </Dialog>
}

export function ReportCard({ summary, period, downloading, onDownload }: { summary: ReviewSummary; period: string; downloading: boolean; onDownload: (format: ReportFormat, filters: ReportFilters) => void }) {
  const [factoryCodes, setFactoryCodes] = useState<string[]>([])
  const [categoryCodes, setCategoryCodes] = useState<string[]>([])
  const [sectionCodes, setSectionCodes] = useState<string[]>([])
  const [includeVas, setIncludeVas] = useState(false)
  const filters: ReportFilters = { factoryCodes, categoryCodes, sectionCodes, includeVas }
  return <Card variant="outlined"><CardContent><Stack spacing={1} sx={{ alignItems: 'flex-start' }}><Typography variant="h6">Monthly Bill Report</Typography><InlineValues values={{ 'Billing Period': period, 'Account Count': String(summary.totalAccounts), 'Actual Bill Total': formatCurrency(summary.totalActualBill), 'Final Deduction Total': formatCurrency(summary.totalFinalDeduction), 'Batch Status': summary.batchStatus }} /><Stack direction="row" spacing={1} sx={{ flexWrap: 'wrap', rowGap: 1, alignItems: 'center' }}><ReportFactorySelect value={factoryCodes} onChange={setFactoryCodes} disabled={downloading} /><ReportCategorySelect value={categoryCodes} onChange={setCategoryCodes} disabled={downloading} /><ReportSectionSelect value={sectionCodes} onChange={setSectionCodes} disabled={downloading} /><FormControlLabel control={<Checkbox checked={includeVas} disabled={downloading} onChange={event => setIncludeVas(event.target.checked)} />} label="Include VAS sheet (Excel)" /><Button variant="contained" startIcon={<DownloadIcon />} disabled={downloading} onClick={() => onDownload('excel', filters)}>{downloading ? 'Downloading…' : 'Download Excel Report'}</Button><Button variant="outlined" startIcon={<PictureAsPdfIcon />} disabled={downloading} onClick={() => onDownload('pdf', filters)}>Download PDF Report</Button></Stack></Stack></CardContent></Card>
}

export function ApprovalHistorySection({ summary }: { summary: ReviewSummary }) { return <Card variant="outlined"><CardContent><Typography variant="h6" sx={{ mb: 1 }}>Approval History</Typography><ApprovalTimeline history={summary.approvalHistory ?? []} /></CardContent></Card> }

function Section({ title, children }: { title: string; children: ReactNode }) { return <Box><Typography variant="subtitle1">{title}</Typography>{children}</Box> }
function SectionValues({ values }: { values: Record<string, string | undefined> }) { return <>{Object.entries(values).map(([key, value]) => <Typography key={key} variant="body2" sx={{ whiteSpace: 'pre-line' }}><strong>{key}:</strong> {value ?? '—'}</Typography>)}</> }
// The same label: value pairs in one line, separated by vertical lines; they wrap onto more lines on narrow screens.
function InlineValues({ values }: { values: Record<string, string | undefined> }) {
  return <Stack direction="row" useFlexGap divider={<Divider orientation="vertical" flexItem />} sx={{ flexWrap: 'wrap', columnGap: 2, rowGap: 0.5, alignItems: 'center', pb: 2 }}>
    {Object.entries(values).map(([key, value]) => <Typography key={key} variant="body2" sx={{ whiteSpace: 'nowrap' }}><strong>{key}:</strong> {value ?? '—'}</Typography>)}
  </Stack>
}
function TextTimeline({ entries, empty }: { entries: string[]; empty: string }) { return entries.length === 0 ? <Typography color="text.secondary">{empty}</Typography> : <AuditTimeline entries={entries} /> }
function displayResponsibility(value?: string) { return value === 'ByUser' ? 'By User' : value === 'ByCompany' ? 'By Company' : 'Unassessed' }
function FilterSelect({ label, value, onChange, options, fullWidth = false }: { label: string; value: string; onChange: (value: string) => void; options: SelectOption[]; fullWidth?: boolean }) { const labelId = `review-filter-${label.toLowerCase().replaceAll(' ', '-')}`; return <FormControl size="small" fullWidth={fullWidth} sx={{ minWidth: fullWidth ? 0 : 170 }}><InputLabel id={labelId}>{label}</InputLabel><Select labelId={labelId} label={label} value={value} onChange={event => onChange(event.target.value)}>{options.map(([optionValue, optionLabel]) => <MenuItem key={optionValue || 'all'} value={optionValue}>{optionLabel}</MenuItem>)}</Select></FormControl> }
function MasterFilter({ label, value, onChange, options, fullWidth = false }: { label: string; value: string; onChange: (value: string) => void; options: MasterOption[]; fullWidth?: boolean }) { return <FilterSelect label={label} value={value} onChange={onChange} fullWidth={fullWidth} options={[['', allLabel(label)], ...options.map(option => [String(option.code ?? option.id), option.name ?? option.id] as const)]} /> }
// "All factories", "All categories", "All sections".
function allLabel(label: string) { const word = label.toLowerCase(); return `All ${word.endsWith('y') ? `${word.slice(0, -1)}ies` : `${word}s`}` }
// Several values ticked at once; value is a comma-separated list of codes and empty means all.
function MasterMultiFilter({ label, value, onChange, options }: { label: string; value: string; onChange: (value: string) => void; options: MasterOption[] }) {
  const labelId = `review-filter-${label.toLowerCase().replaceAll(' ', '-')}`
  const selected = value.split(',').filter(Boolean)
  const nameFor = (code: string) => options.find(option => String(option.code ?? option.id) === code)?.name ?? code
  return <FormControl size="small" fullWidth sx={{ minWidth: 0 }}>
    <InputLabel id={labelId} shrink>{label}</InputLabel>
    <Select multiple displayEmpty notched labelId={labelId} label={label} value={selected}
      onChange={event => { const next = event.target.value; const codes = typeof next === 'string' ? next.split(',') : next; onChange(codes.includes('') ? '' : codes.join(',')) }}
      renderValue={codes => codes.length === 0 ? allLabel(label) : codes.map(nameFor).join(', ')}>
      <MenuItem value=""><Checkbox size="small" checked={selected.length === 0} /><ListItemText primary={allLabel(label)} /></MenuItem>
      {options.map(option => { const code = String(option.code ?? option.id); return <MenuItem key={code} value={code}><Checkbox size="small" checked={selected.includes(code)} /><ListItemText primary={option.name ?? code} /></MenuItem> })}
    </Select>
  </FormControl>
}
function message(reason: unknown, fallback: string) { return reason instanceof Error ? reason.message : fallback }
