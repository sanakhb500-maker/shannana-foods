import { z } from 'zod'
import { SYNC_FILTERS } from '../services/adminErpSync.service.js'

const blank = (value) => (typeof value === 'string' && value.trim() === '' ? undefined : value)

export const erpSyncListQuery = z.object({
  status: z.enum(SYNC_FILTERS).default('all'),
  search: z.preprocess(blank, z.string().trim().max(100, 'عبارة البحث طويلة').optional()),
  page: z.preprocess(blank, z.coerce.number().int().min(1).max(100000).default(1)),
  pageSize: z.preprocess(blank, z.coerce.number().int().min(1).max(100).default(20)),
})
