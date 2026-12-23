#pragma once

#define FLASH_PAGE_SIZE 256u
#define FLASH_SECTOR_SIZE 4096u
#define FLASH_DEVINFO_SIZE_2M 9
#define FLASH_DEVINFO_SIZE_16M 12
void flash_devinfo_set_cs_size(unsigned cs, unsigned size);
