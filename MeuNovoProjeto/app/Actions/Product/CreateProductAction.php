<?php

namespace App\Actions\Product;

use App\Models\Product;

class CreateProductAction
{
    /**
     * @param array $data
     * @return Product
     */
    public function execute(array $data): Product
    {
        return Product::create($data);
    }
}
