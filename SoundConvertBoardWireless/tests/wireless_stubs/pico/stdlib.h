#include <stdint.h>
#include <stdbool.h>
uint64_t time_us_64(void);
uint32_t time_us_32(void);
#define GPIO_IN 0
void gpio_init(unsigned gpio);
void gpio_set_dir(unsigned gpio,bool out);
void gpio_pull_up(unsigned gpio);
bool gpio_get(unsigned gpio);
void sleep_ms(unsigned ms);
